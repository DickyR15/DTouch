using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using IPhoneMirror.App.Localization;
using IPhoneMirror.App.Services;
using IPhoneMirror.App.Updater;
using IPhoneMirror.App.ViewModels;
using IPhoneMirror.App.Windows;

namespace IPhoneMirror.App.Runtime.Tests;

internal static partial class Program
{
    private sealed class NoticeTestClock : TimeProvider
    {
        private long _ticks = 1;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        internal void Advance(TimeSpan elapsed) => _ticks += elapsed.Ticks;
    }

    private static int RunSetupNoticeCountdownTests(string output)
    {
        Directory.CreateDirectory(output);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var app = new App { IsUiPreviewMode = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        SetKeyboardField(app, "_settingsStore", new UpdateSettingsStore(Path.Combine(Path.GetFullPath(output), "settings.json")));
        var main = CreateWorkspaceTestWindow(app, includeNativePreview: false);
        var vm = (MainViewModel)main.DataContext;
        FirstRunSetupWindow? notice = null;
        try
        {
            foreach (var language in new[] { "zh-CN", "zh-TW", "zh-HK", "en-US", "ja-JP" })
            foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                LocalizationService.SetLanguage(language); ThemeService.Apply(theme);
                var store = new FirstRunSetupStore(Path.Combine(Path.GetFullPath(output), language + theme + ".json"));
                store.Save(new FirstRunSetupState { Step = SetupStep.FreeSoftwareNotice });
                var clock = new NoticeTestClock();
                notice = new FirstRunSetupWindow(vm, store, previewOnly: true) { Width = 880, Height = 760, NoticeTimeProvider = clock };
                notice.Show(); ToolsPump();
                var next = (Button)notice.FindName("Next");
                var skip = (Button)notice.FindName("Skip");
                InteractionAssert(!next.IsEnabled && next.Content.ToString()!.Contains('3') && !skip.IsVisible,
                    "Entry must show the three-second countdown and hide Skip.");
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                KeyboardCall(notice, "SkipClick", skip, new RoutedEventArgs());
                KeyboardCall(notice, "SkipCurrentStep");
                ToolsComplete((Task)KeyboardCall(notice, "AdvanceAsync")!);
                InteractionAssert(notice.State.Step == SetupStep.FreeSoftwareNotice,
                    "Routed clicks, skip and direct advance must all respect the reading delay.");
                if (language == "zh-CN") SaveWindowRender(notice, Path.Combine(output, theme + "-reading-3s.png"));
                clock.Advance(TimeSpan.FromMilliseconds(2999));
                KeyboardCall(notice, "UpdateNoticeCountdown");
                typeof(FirstRunSetupWindow).GetMethod("Render", KeyboardTestMembers | System.Reflection.BindingFlags.DeclaredOnly)!.Invoke(notice, null);
                InteractionAssert(!next.IsEnabled && next.Content.ToString()!.Contains('1'),
                    "The timer must not round up elapsed time or reset on rerender.");
                clock.Advance(TimeSpan.FromMilliseconds(1));
                KeyboardCall(notice, "UpdateNoticeCountdown");
                notice.UpdateLayout(); ToolsPump();
                InteractionAssert(next.IsEnabled && next.Content.ToString() == LocalizationService.Get("SetupNoticeContinue"),
                    "At exactly three seconds the explicit Continue action must become available.");
                if (language == "zh-CN") SaveWindowRender(notice, Path.Combine(output, theme + "-ready.png"));
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); ToolsPump();
                InteractionAssert(notice.State.Step == SetupStep.ApplicationMode,
                    "Continue must bypass donation and open application mode.");
                InteractionAssert(!ComponentVisuals<Image>(notice).Any(image =>
                    System.Windows.Automation.AutomationProperties.GetAutomationId(image) is "SetupWeChatDonationQrCode" or "SetupAlipayDonationQrCode"),
                    "The setup must not display payment QR codes.");
                store.Save(new FirstRunSetupState { Step = SetupStep.SupportAuthor, Disposition = SetupDisposition.InProgress });
                InteractionAssert(store.Load().Step == SetupStep.ApplicationMode, "Legacy donation checkpoint must resume at application mode.");
                store.Save(notice.State);
                ((Button)notice.FindName("Previous")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); ToolsPump();
                InteractionAssert(notice.State.Step == SetupStep.FreeSoftwareNotice && !next.IsEnabled &&
                    next.Content.ToString()!.Contains('3'), "Reentering the page must start a fresh visible countdown.");
                var timer = (DispatcherTimer)KeyboardField(notice, "_noticeTimer");
                SetKeyboardField(notice, "_allowClose", true); notice.Close();
                InteractionAssert(!timer.IsEnabled, "Closing setup must stop the countdown timer.");
                notice = null;
            }
            Console.WriteLine("PASS notice: 3-second reading gate, donation-free forward/back navigation, legacy checkpoint migration, timer cleanup and both themes in five languages.");
            return 0;
        }
        finally
        {
            if (notice is not null) { SetKeyboardField(notice, "_allowClose", true); notice.Close(); }
            CloseWorkspaceTestWindow(main); app.Shutdown();
        }
    }
}
