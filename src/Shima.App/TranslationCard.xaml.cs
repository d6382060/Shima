using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Shima.Core;
using Microsoft.Web.WebView2.Core;

namespace Shima;

public partial class IslandWindow
{
    internal Func<bool>? TranslationUseDoubao { get; set; }
    private CancellationTokenSource? _translationJob;
    private double _translationHeight;

    private void ToggleTranslation()
    {
        // A second press dismisses the result, even if the original selection is still active.
        if (TranslationHost.Content is TranslationCard { IsResult: true })
        {
            CloseTranslation();
            return;
        }

        BeginTranslation(null, TranslationUseDoubao?.Invoke() == true);
    }

    private void CloseTranslation()
    {
        var old = _translationJob;
        _translationJob = null;
        old?.Cancel();
        RemoveTranslationOverlay();
    }

    private void RemoveTranslationOverlay()
    {
        if (TranslationHost.Content is null) return;
        var wasResult = TranslationHost.Content is TranslationCard { IsResult: true };
        TranslationHost.Visibility = Visibility.Collapsed;
        TranslationHost.Content = null;
        IslandScaleRoot.Visibility = Visibility.Visible;
        _translationHeight = 0;
        if (_isClosed) return;
        UpdateWindowHeight();
        if (wasResult) SyncBackdropSamplingTimer();
    }

    private void DisplayTranslation(TranslationCard view, bool expand)
    {
        // Reuse the existing island HWND, monitor and DPI. Waiting never changes the island content.
        TranslationHost.LayoutTransform = new ScaleTransform(_islandScale, _islandScale);
        var top = expand ? 6 : Math.Max(25, Math.Ceiling(_height.Current) + 13);
        TranslationHost.Margin = new Thickness(0,top * _islandScale,0,0);
        view.Measure(new Size(810, double.PositiveInfinity));
        _translationHeight = ScaleWindowDimension(top + view.DesiredSize.Height + 2);
        TranslationHost.Content = view;
        if (expand) SyncBackdropSamplingTimer();
        IslandScaleRoot.Visibility = expand ? Visibility.Hidden : Visibility.Visible;
        TranslationHost.Visibility = Visibility.Visible;
        UpdateWindowHeight();
        if (expand) view.Reveal(Math.Clamp(_width.Current,32,view.DesiredSize.Width),Math.Max(10,_height.Current));
    }

    private async void BeginTranslation(string? retry, bool doubao)
    {
        CloseTranslation();
        if (_isClosed || _manuallyHidden || _powerState.DesktopPaused || !IsVisible) return;
        using var job = _translationJob = new CancellationTokenSource();
        var token = job.Token;
        try
        {
            var text = retry;
            if (text == null)
            {
                var selection = await TranslationCapture.ReadAsync(token);
                token.ThrowIfCancellationRequested();
                if (selection.Source != "selection" || string.IsNullOrWhiteSpace(selection.Text))
                {
                    var note = new TranslationCard(selection.Error ?? "请先选中文字。");
                    DisplayTranslation(note,false);
                    await note.FlashAsync(2150,token);
                    return;
                }
                text = selection.Text;
            }

            var toast = new TranslationCard(Loc.Pick("Starting translation","开始翻译"));
            DisplayTranslation(toast,false);
            await toast.FlashAsync(480,token);
            token.ThrowIfCancellationRequested();
            RemoveTranslationOverlay();
            // Commit the final transparent frame before invoking either provider.
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
            token.ThrowIfCancellationRequested();
            if (!IsVisible || _manuallyHidden || _powerState.DesktopPaused) return;

            string? translated = null, failure = null;
            bool toEnglish = TranslationCard.ShouldTranslateToEnglish(text);
            using (var http = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                http.CancelAfter(TimeSpan.FromSeconds(22));
                try
                {
                    translated = doubao
                        ? await DoubaoTranslation.TranslateAsync(this,text,toEnglish,http.Token)
                        : await GoogleTranslation.TranslateAsync(text,toEnglish,http.Token);
                    http.Token.ThrowIfCancellationRequested();
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { failure = "翻译超时"; }
                catch (WebView2RuntimeNotFoundException) { failure = "豆包需要 WebView2 运行时"; }
                catch (InvalidOperationException ex) { failure = ex.Message.Length <= 64 ? ex.Message : "翻译失败"; }
                catch (Exception ex) when (ex is not OperationCanceledException) { failure = "翻译服务暂不可用"; }
            }
            token.ThrowIfCancellationRequested();
            if (!IsVisible || _manuallyHidden || _powerState.DesktopPaused) return;
            if (failure != null || string.IsNullOrWhiteSpace(translated))
            {
                var failed = new TranslationCard(failure ?? "翻译失败");
                failed.ShowActions(doubao);
                failed.Retry.Click += (_,_) => { if (!token.IsCancellationRequested) BeginTranslation(text,doubao); };
                failed.SwitchEngine.Click += (_,_) => { if (!token.IsCancellationRequested) BeginTranslation(text,!doubao); };
                failed.Login.Click += async (_,_) =>
                {
                    if (token.IsCancellationRequested) return;
                    failed.LoggingIn = true;
                    failed.Actions.IsEnabled = false;
                    try
                    {
                        await DoubaoTranslation.SignInAsync(this);
                        if (!token.IsCancellationRequested) failed.Hint.Text = "如已完成登录，请重试。";
                    }
                    catch { failed.Hint.Text = "登录窗口打开失败，请重试。"; }
                    finally { failed.Actions.IsEnabled = true; failed.LoggingIn = false; }
                };
                DisplayTranslation(failed,false);
                await failed.DwellAsync(12, token);
            }
            else
            {
                var result = new TranslationCard(text,translated,toEnglish,doubao);
                DisplayTranslation(result,true);
                await result.DwellAsync(Math.Clamp(6 + translated.Length/20, 7, 24),token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Diag.Log("[translation] " + ex.GetType().Name); }
        finally
        {
            if (ReferenceEquals(job,_translationJob))
            {
                _translationJob = null;
                RemoveTranslationOverlay();
            }
        }
    }
}

public partial class TranslationCard : UserControl
{
    internal bool IsResult => Body.Visibility == Visibility.Visible;
    internal bool LoggingIn { get; set; }

    internal TranslationCard(string message)
    {
        InitializeComponent();
        Hint.Text = message;
        IsHitTestVisible = false;
    }

    internal TranslationCard(string text,string translation,bool toEnglish,bool doubao)
    {
        InitializeComponent();
        Notice.Visibility = Visibility.Collapsed;
        Body.Visibility = Visibility.Visible;
        Original.Text = text;
        Result.Text = translation;
        Direction.Text = toEnglish ? "中文    →    English" : "English    →    中文";
        Provider.Text = doubao ? Loc.Pick("Doubao","豆包翻译") : Loc.Pick("Google","谷歌翻译");
        Surface.Padding = new Thickness(20,15,20,16);
    }

    internal void ShowActions(bool doubao)
    {
        IsHitTestVisible = true;
        Dot.Fill = Brushes.SandyBrown;
        Actions.Visibility = Visibility.Visible;
        Login.Visibility = doubao ? Visibility.Visible : Visibility.Collapsed;
        SwitchEngine.Content = doubao ? "用谷歌翻译" : "用豆包翻译";
    }

    internal static bool ShouldTranslateToEnglish(string s)
    {
        int han = 0, english = 0;
        foreach (var ch in s)
        {
            if (ch is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff') han++;
            if (char.IsAsciiLetter(ch)) english++;
        }
        return han > 0 && han * 4 >= english;
    }

    private Task FadeAsync(double start,double end,int ms,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!SystemParameters.ClientAreaAnimation) { Opacity = end; return Task.CompletedTask; }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var animation = new DoubleAnimation(start,end,TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        animation.Completed += (_,_) => done.TrySetResult();
        BeginAnimation(OpacityProperty,animation);
        return done.Task.WaitAsync(token);
    }

    internal async Task FlashAsync(int holdMs,CancellationToken token)
    {
        await FadeAsync(0,1,140,token);
        await Task.Delay(holdMs,token);
        await FadeAsync(1,0,250,token);
    }

    internal void Reveal(double width,double height)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        double w = DesiredSize.Width, h = DesiredSize.Height;
        var opening = new RectangleGeometry(new Rect(0,0,w,h),24,24);
        Clip = opening;
        opening.BeginAnimation(RectangleGeometry.RectProperty,
            new RectAnimation(new Rect((w-width)/2,0,width,Math.Min(height,h)),new Rect(0,0,w,h),
                TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        Body.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(230)));
    }

    internal async Task DwellAsync(int seconds, CancellationToken token)
    {
        int remaining = seconds * 5;
        while (remaining > 0)
        {
            await Task.Delay(200,token);
            if (LoggingIn) remaining = seconds * 5;
            else if (IsMouseOver) remaining = Math.Max(remaining,10);
            else remaining--;
        }
        await FadeAsync(1,0,180,token);
    }
}
