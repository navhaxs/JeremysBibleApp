using System;
using System.Threading;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MyBibleApp.Helpers;
using MyBibleApp.ViewModels;

namespace MyBibleApp.Views;

public partial class DebugLogsView : UserControl
{
    private CancellationTokenSource? _scrollDebounceCts;

    public DebugLogsView()
    {
        InitializeComponent();
        AttachLogAutoscroll();
    }

    private void AttachLogAutoscroll()
    {
        if (this.FindControl<ListBox>("LogsListBox") is not { } logsListBox)
            return;

        logsListBox.PropertyChanged += (_, args) =>
        {
            if (args.Property.Name == nameof(ListBox.ItemsSource))
                RequestScrollToBottom();
        };
    }

    private void RequestScrollToBottom()
    {
        _scrollDebounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scrollDebounceCts = cts;

        DispatcherTimer.RunOnce(() =>
        {
            if (cts.IsCancellationRequested)
                return;

            ScrollToBottom();
        }, TimeSpan.FromMilliseconds(100));
    }

    private void ScrollToBottom()
    {
        if (this.FindControl<ListBox>("LogsListBox") is not { } logsListBox)
            return;

        if (logsListBox.ItemCount == 0)
            return;

        logsListBox.ScrollIntoView(logsListBox.ItemCount - 1);
    }

    private async void OnCopyAllClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not AppViewModel vm)
            return;

        var copyBox = this.FindControl<TextBox>("CopyHelperTextBox");
        if (copyBox == null)
            return;

        copyBox.Text = string.Join(Environment.NewLine, vm.SyncDebugLogs);
        copyBox.Focus();
        copyBox.SelectAll();
        copyBox.Copy();
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AppViewModel vm)
            vm.ClearSyncDebugLogs();
    }

    private async void OnCopyTraceClick(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard == null) return;

        await clipboard.SetValueAsync(DataFormat.Text, ScrollTrace.Snapshot());
        UpdateTraceStatus($"copied {ScrollTrace.Count} lines");
    }

    private void OnClearTraceClick(object? sender, RoutedEventArgs e)
    {
        ScrollTrace.Clear();
        UpdateTraceStatus();
    }

    // The trace grows while the user is on another tab, so the count is refreshed on a timer while visible.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _statusTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick -= OnStatusTick;
        _statusTimer.Tick += OnStatusTick;
        _statusTimer.Start();
        UpdateTraceStatus();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _statusTimer?.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    private DispatcherTimer? _statusTimer;

    private void OnStatusTick(object? sender, EventArgs e) => UpdateTraceStatus();

    private void UpdateTraceStatus(string? note = null)
    {
        if (this.FindControl<TextBlock>("TraceStatusText") is not { } text) return;
        var dropped = ScrollTrace.Dropped > 0 ? $", {ScrollTrace.Dropped} oldest dropped" : "";
        text.Text = $"{ScrollTrace.Count} trace lines{dropped}" + (note != null ? $" ({note})" : "");
    }
}
