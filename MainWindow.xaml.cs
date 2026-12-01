using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TheShutdownButton;

public partial class MainWindow : Window
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(10);
    private readonly CancellationTokenSource monitorCancellation = new();
    private readonly Func<PowerAction, Task<int>> requestPowerAction;
    private Button? previousFocus;
    private PowerAction? pendingAction;
    private bool sendingRequest;

    public MainWindow() : this(RequestWindowsPowerAction)
    {
    }

    internal MainWindow(Func<PowerAction, Task<int>> requestPowerAction)
    {
        this.requestPowerAction = requestPowerAction;
        InitializeComponent();
        FitInitialSizeToWorkArea();
        ComputerName.Text = Environment.MachineName;
        ComputerName.ToolTip = ComputerName.Text;
        CpuCard.Content = new Metric("CPU", "—", "全体の使用率");
        GpuCard.Content = new Metric("GPU", "—", "最も負荷の高いエンジン");
        RamCard.Content = new Metric("RAM", "—", "使用中 / 総容量");
        VramCard.Content = new Metric("VRAM", "—", "専用 GPU メモリ");
        StorageCard.Content = new Metric("ストレージ", "—", "固定ドライブの空き容量");
        DiskReadText.Text = DiskWriteText.Text = NetworkReceiveText.Text = NetworkSendText.Text = "—";
        SampleTimeText.Text = "計測中…";
    }

    private void FitInitialSizeToWorkArea()
    {
        const double aspectRatio = 16.0 / 9.0;
        var workArea = SystemParameters.WorkArea;
        var fittedWidth = Math.Min(workArea.Width, workArea.Height * aspectRatio);
        if (fittedWidth > 0 && fittedWidth < Width)
        {
            var fittedHeight = fittedWidth / aspectRatio;
            MinWidth = Math.Min(MinWidth, fittedWidth);
            MinHeight = Math.Min(MinHeight, fittedHeight);
            Width = fittedWidth;
            Height = fittedHeight;
        }
    }

    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= WindowLoaded;
        var cancellation = monitorCancellation.Token;
        try
        {
            using var monitor = await Task.Run(() => new PerformanceMonitor(), cancellation);
            var snapshot = await Task.Run(monitor.Sample, cancellation);
            if (ConfirmationLayer.Visibility != Visibility.Visible)
            {
                DisplaySnapshot(snapshot, initializing: true);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), cancellation);
            while (!cancellation.IsCancellationRequested)
            {
                snapshot = await Task.Run(monitor.Sample, cancellation);
                if (!cancellation.IsCancellationRequested && WindowState != WindowState.Minimized
                    && ConfirmationLayer.Visibility != Visibility.Visible)
                {
                    DisplaySnapshot(snapshot, initializing: false);
                }

                await Task.Delay(RefreshInterval, cancellation);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
    }

    private void WindowClosed(object? sender, EventArgs e)
    {
        monitorCancellation.Cancel();
        monitorCancellation.Dispose();
    }

    private void DisplaySnapshot(PerformanceSnapshot snapshot, bool initializing)
    {
        var unavailable = initializing ? "—" : "取得不可";
        CpuCard.Content = new Metric("CPU", PercentText(snapshot.Cpu, unavailable), "全体の使用率", snapshot.Cpu);
        GpuCard.Content = new Metric("GPU", PercentText(snapshot.Gpu, unavailable), "最も負荷の高いエンジン", snapshot.Gpu);
        RamCard.Content = snapshot.Ram is { } ram
            ? new Metric("RAM", PercentText(ram.Percent, unavailable), $"{SizeText(ram.Used)} / {SizeText(ram.Total)} 使用中", ram.Percent)
            : new Metric("RAM", unavailable, "使用中 / 総容量");
        VramCard.Content = snapshot.VramUsed is { } usedVram
            ? new Metric("VRAM", SizeText(usedVram), snapshot.VramTotal is { } total
                ? $"使用中 / 全 {SizeText(total)}"
                : "専用 GPU メモリ使用量", snapshot.VramPercent)
            : new Metric("VRAM", unavailable, "専用 GPU メモリ");
        StorageCard.Content = snapshot.Storage is { } storage
            ? new Metric("ストレージ", SizeText(storage.Total - storage.Used), $"空き / {SizeText(storage.Total)}", 100 - storage.Percent)
            : new Metric("ストレージ", unavailable, "固定ドライブの空き容量");
        StorageCard.ToolTip = snapshot.Volumes.Count > 0
            ? string.Join(Environment.NewLine, snapshot.Volumes.Select(volume =>
                $"{volume.Name}  空き {SizeText(volume.Free)} / {SizeText(volume.Total)}"))
            : null;
        DiskReadText.Text = RateText(snapshot.DiskRead, unavailable);
        DiskWriteText.Text = RateText(snapshot.DiskWrite, unavailable);
        NetworkReceiveText.Text = RateText(snapshot.NetworkReceive, unavailable);
        NetworkSendText.Text = RateText(snapshot.NetworkSend, unavailable);

        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        UptimeText.Text = uptime.Days > 0
            ? $"稼働時間  {uptime.Days}日 {uptime.Hours}時間 {uptime.Minutes}分"
            : $"稼働時間  {uptime.Hours}時間 {uptime.Minutes}分";
        SampleTimeText.Text = initializing ? "計測中…" : $"最終更新  {DateTime.Now:HH:mm:ss}   /   10秒間隔";
    }

    private static string PercentText(double? percent, string unavailable) =>
        percent is { } value ? $"{value:0}%" : unavailable;

    private static string RateText(double? bytesPerSecond, string unavailable) =>
        bytesPerSecond is { } value ? $"{SizeText(value)}/s" : unavailable;

    private static string SizeText(double bytes)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        int unit = 0;
        while (bytes >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        return $"{bytes:0.#} {units[unit]}";
    }

    private void ShutdownClicked(object sender, RoutedEventArgs e) => ShowConfirmation(PowerAction.Shutdown, ShutdownButton);

    private void RestartClicked(object sender, RoutedEventArgs e) => ShowConfirmation(PowerAction.Restart, RestartButton);

    private void ShowConfirmation(PowerAction action, Button source)
    {
        if (ConfirmationLayer.Visibility == Visibility.Visible)
        {
            return;
        }

        previousFocus = source;
        pendingAction = action;
        var label = PowerLabel(action);
        ConfirmationTitle.Text = $"{label}しますか？";
        ConfirmationMessage.Text = $"{Environment.MachineName} の作業を保存してください。実行すると、RDP セッションは切断されます。";
        CancelButton.Content = "キャンセル";
        ConfirmButton.Content = $"{label}を実行";
        var accent = (Brush)FindResource(action == PowerAction.Shutdown ? "Rust" : "Teal");
        ConfirmButton.Background = accent;
        ConfirmButton.BorderBrush = accent;
        ConfirmButton.Foreground = Brushes.White;
        ConfirmButton.Visibility = Visibility.Visible;
        ConfirmationLayer.Visibility = Visibility.Visible;
        Dashboard.IsEnabled = false;
        CancelButton.Focus();
    }

    private void CancelClicked(object sender, RoutedEventArgs e) => CloseConfirmation();

    private void CloseConfirmation()
    {
        if (sendingRequest || ConfirmationLayer.Visibility != Visibility.Visible)
        {
            return;
        }

        pendingAction = null;
        ConfirmationLayer.Visibility = Visibility.Collapsed;
        Dashboard.IsEnabled = true;
        previousFocus?.Focus();
    }

    private void WindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ConfirmationLayer.Visibility == Visibility.Visible)
        {
            CloseConfirmation();
            e.Handled = true;
        }
    }

    private async void ConfirmClicked(object sender, RoutedEventArgs e)
    {
        if (pendingAction is not { } action || sendingRequest)
        {
            return;
        }

        pendingAction = null;
        sendingRequest = true;
        CancelButton.IsEnabled = false;
        ConfirmButton.IsEnabled = false;
        ConfirmationMessage.Text = "Windows に要求を送信しています…";

        var succeeded = false;
        try
        {
            int exitCode = await requestPowerAction(action);
            succeeded = exitCode == 0;
            ConfirmationMessage.Text = succeeded
                ? "Windows が電源操作の要求を受け付けました。"
                : $"Windows が要求を受け付けませんでした（終了コード {exitCode}）。";
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ConfirmationMessage.Text = $"Windows の電源コマンドを起動できませんでした。{error.Message}";
        }
        finally
        {
            sendingRequest = false;
            ConfirmationTitle.Text = succeeded ? $"{PowerLabel(action)}を要求しました" : "電源操作に失敗しました";
            ConfirmButton.Visibility = Visibility.Hidden;
            ConfirmButton.IsEnabled = true;
            CancelButton.Content = "閉じる";
            CancelButton.IsEnabled = true;
            CancelButton.Focus();
        }
    }

    private static string PowerLabel(PowerAction action) => action == PowerAction.Shutdown ? "シャットダウン" : "再起動";

    private static async Task<int> RequestWindowsPowerAction(PowerAction action)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            Arguments = action == PowerAction.Shutdown ? "/s /t 0" : "/r /t 0"
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("shutdown.exe を開始できませんでした。");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    internal enum PowerAction { Shutdown, Restart }

    private sealed record Metric(string Title, string Value, string Detail, double? Percent = null)
    {
        public Visibility MeterVisibility => Percent.HasValue ? Visibility.Visible : Visibility.Hidden;
    }
}
