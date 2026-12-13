using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.ViewModels;

namespace SwarmDeck.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        KeyDown += OnWindowKeyDown;
    }

    private void OnSidebarAgentPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm &&
            sender is Control { DataContext: AgentItem agent })
        {
            vm.FilterBySidebarAgentCommand.Execute(agent.Id);
        }
    }

    private async void OnCopyMcpUrlClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(vm.McpEndpointUrl);
        }

        vm.NotifyMcpUrlCopied();
    }

    private async void OnCopyMcpConfigClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(vm.BuildMcpClientConfigJson());
        }

        vm.NotifyMcpConfigCopied();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        if (vm.IsServerSettingsOpen)
        {
            vm.CloseServerSettingsCommand.Execute(null);
            e.Handled = true;
        }
        else if (KanbanBoardControl.IsActivelyDragging)
        {
            KanbanBoardControl.CancelActiveDrag();
            e.Handled = true;
        }
        else if (TimelineViewControl.IsManipulatingBar)
        {
            TimelineViewControl.CancelActiveManipulation();
            e.Handled = true;
        }
        else if (vm.Inspector.IsOpen)
        {
            vm.Inspector.CloseCommand.Execute(null);
            e.Handled = true;
        }
        else if (vm.Kanban.IsCreateModalOpen)
        {
            vm.Kanban.CancelCreateTaskCommand.Execute(null);
            e.Handled = true;
        }
    }
}
