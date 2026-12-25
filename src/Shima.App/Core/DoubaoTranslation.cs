using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Shima.Core;

// The login window and the translation transport use one Shima-only WebView2 profile.
// No credentials are copied from the user's browser or exposed to the host.
internal static class DoubaoTranslation
{
    private static Task<CoreWebView2Environment>? _environment;
    private const string Home = "https://www.doubao.com/";
    private static readonly string Tab = Guid.NewGuid().ToString();
    private static Task<CoreWebView2Environment> EnvironmentAsync()
    {
        if (_environment is null || _environment.IsFaulted || _environment.IsCanceled)
        {
            string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Shima", "DoubaoProfile");
            _environment = CoreWebView2Environment.CreateAsync(null, profile);
        }
        return _environment;
    }

    public static async Task SignInAsync(Window owner)
    {
        var env = await EnvironmentAsync();
        if (!owner.IsVisible) return;
        var browser = new WebView2();
        var window = new Window
        {
            Title = "豆包 · www.doubao.com    登录后关闭此窗口，回到灵动岛翻译",
            Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = Math.Min(960, SystemParameters.WorkArea.Width),
            Height = Math.Min(740, SystemParameters.WorkArea.Height),
            Content = browser, Topmost = true
        };
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed += (_, _) => { browser.Dispose(); ended.TrySetResult(); };
        window.Show();
        try
        {
            await browser.EnsureCoreWebView2Async(env);
            if (ended.Task.IsCompleted) return;
            var core = browser.CoreWebView2;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.NavigationStarting += (_, args) =>
            {
                args.Cancel = !Uri.TryCreate(args.Uri, UriKind.Absolute, out var u)
                    || u.Scheme != "https" || !(u.Host == "doubao.com" || u.Host.EndsWith(".doubao.com", StringComparison.OrdinalIgnoreCase));
            };
            core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.DownloadStarting += (_, args) => args.Cancel = true;
            core.Navigate(Home);
            await ended.Task;
        }
        finally { if (window.IsVisible) window.Close(); }
    }

    public static async Task<string> TranslateAsync(Window owner, string text, bool toEnglish, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 3000) throw new InvalidOperationException("请选择 1 至 3000 个字符。");
        token.ThrowIfCancellationRequested();
        var env = await EnvironmentAsync().WaitAsync(token);
        var handle = new WindowInteropHelper(owner).Handle;
        if (handle == IntPtr.Zero) throw new OperationCanceledException();
        var pending = env.CreateCoreWebView2ControllerAsync(handle);
        CoreWebView2Controller ctl;
        try { ctl = await pending.WaitAsync(token); }
        catch (OperationCanceledException)
        {
            _ = CloseWhenReadyAsync(pending);
            throw;
        }
        try
        {
            token.ThrowIfCancellationRequested();
            ctl.IsVisible = false;
            var core = ctl.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            var complete = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            string page = Home + "shima-local-" + Guid.NewGuid().ToString("N");
            bool served = false;
            core.AddWebResourceRequestedFilter(page, CoreWebView2WebResourceContext.Document);
            core.WebResourceRequested += (_, e) =>
            {
                if (e.Request.Uri != page) return;
                e.Response = env.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(Document)),
                    200, "OK", "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer");
                served = true;
            };
            core.NavigationStarting += (_, e) => e.Cancel = e.Uri != page || e.IsRedirected;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NavigationCompleted += (_, e) =>
            {
                if (!served || !e.IsSuccess || core.Source != page)
                    complete.TrySetException(new InvalidOperationException("豆包会话初始化失败，请重试。"));
            };
            core.WebMessageReceived += (_, e) =>
            {
                if (!served || e.Source != page || core.Source != page || token.IsCancellationRequested) return;
                try
                {
                    var data = e.TryGetWebMessageAsString();
                    if (data == "ready")
                        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { text, target = toEnglish ? "en" : "zh", tab = Tab }));
                    else complete.TrySetResult(data);
                }
                catch { complete.TrySetException(new InvalidOperationException("豆包会话异常，请重试。")); }
            };
            core.Navigate(page);
            return Parse(await complete.Task.WaitAsync(token));
        }
        finally { ctl.Close(); }
    }

    private static async Task CloseWhenReadyAsync(Task<CoreWebView2Controller> pending)
    {
        try { (await pending).Close(); } catch { }
    }

    internal static string Parse(string response)
    {
        if (response.Length > 262144) throw new InvalidOperationException("豆包返回内容过长。");
        if (response == "network") throw new InvalidOperationException("连接豆包失败，请检查网络。");
        if (response == "auth") throw Failure("710012001");
        if (response == "busy") throw Failure("710012007");
        string? result = null;
        foreach (var block in response.ReplaceLineEndings("\n").Split("\n\n"))
        {
            var value = block.Trim();
            if (string.IsNullOrEmpty(value)) continue;
            var lines = value.Split('\n');
            var evt = lines.FirstOrDefault(s => s.StartsWith("event:"))?[6..].Trim();
            if (evt == "done") break;
            if (evt is not ("json" or "err") && !value.StartsWith('{')) continue;
            var json = value.StartsWith('{') ? value :
                string.Join("\n",lines.Where(s => s.StartsWith("data:")).Select(s => s[5..].TrimStart()));
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var code = root.TryGetProperty("code", out var c) ? c.ToString() : "";
            if (evt == "err" || code != "0") throw Failure(code);
            foreach (var item in root.GetProperty("data").GetProperty("items").EnumerateArray())
            {
                if (item.GetProperty("index").GetInt32() == 0 && item.GetProperty("res").GetString() is { } t)
                    result ??= t.Trim();
            }
        }
        return string.IsNullOrWhiteSpace(result) ? throw Failure("") : result;
    }

    private static InvalidOperationException Failure(string code) => new(code switch
    {
        "710012000" or "710012001" or "710022013" => "请先登录豆包，登录后关闭登录窗口并重试。",
        "710012007" or "676010003" => "豆包当前繁忙，请稍后重试。",
        "710022002" or "710022004" => "豆包拒绝了这次翻译，请稍后重试。",
        _ => "豆包未返回有效译文，请稍后重试。"
    });

    // Local-only page. The selection travels by structured messages, never as script or a URL.
    private const string Document = """
    <!doctype html><meta charset="utf-8">
    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; connect-src 'self'; script-src 'unsafe-inline'">
    <script>
    const bridge = window.chrome.webview;
    bridge.addEventListener('message', async event => {
      try {
        const {text,target,tab} = event.data;
        let device = localStorage.getItem('shimaTranslationDevice');
        if (!/^\d{18}$/.test(device)) {
          const part = () => String(Math.floor(1e8 + crypto.getRandomValues(new Uint32Array(1))[0] / 4294967296 * 9e8));
          device = part() + part();
          localStorage.setItem('shimaTranslationDevice',device);
        }
        const query = new URLSearchParams({
          language:'zh',browser_language:navigator.language,device_platform:'web',
          aid:'586864',real_aid:'586864',pkg_type:'release_version',device_id:'0',
          tea_uuid:device,web_id:device,is_new_user:'0',region:'',sys_region:'',
          'use-olympus-account':'1',samantha_web:'1',version:'1.38.0',
          version_code:'20800',pc_version:'1.38.0',web_tab_id:tab
        });
        const post = (path,headers,body) => fetch(path+'?'+query, {
          method:'POST',mode:'same-origin',credentials:'same-origin',redirect:'error',cache:'no-store',
          headers:{'Content-Type':'application/json',...headers},body
        });
        const init = await post('/alice/user/launch',{'Agw-Js-Conv':'str'});
        if (init.ok) {
          const {data} = await init.json();
          if (data?.config?.ttwid && data.config.web_id) query.set('device_id',String(data.config.web_id));
          query.set('region',data?.country||'');
          query.set('sys_region',data?.country||'');
        }
        const r = await post('/samantha/plugin/stream_article_translate',
          {Accept:'text/event-stream'},JSON.stringify({raw_text:[text],target_lang:target,translate_service:'1'}));
        if (!r.ok) return bridge.postMessage([401,403].includes(r.status)?'auth':r.status===429?'busy':'network');
        const reader=r.body.getReader(), decoder=new TextDecoder();
        let buf='', size=0;
        while (true) {
          const {value,done}=await reader.read();
          if (done) break;
          if ((size+=value.length)>262144) { await reader.cancel(); return bridge.postMessage('invalid'); }
          buf+=decoder.decode(value,{stream:true});
          if (/(^|\n)event:\s*done(\s|$)/.test(buf)) { await reader.cancel(); break; }
        }
        bridge.postMessage(buf+decoder.decode());
      } catch { bridge.postMessage('network'); }
    },{once:true});
    bridge.postMessage('ready');
    </script>
    """;
}
