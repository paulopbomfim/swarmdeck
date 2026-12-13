using Avalonia.Controls;
using Avalonia.Input;
using SwarmDeck.Desktop.Models;
using SwarmDeck.Desktop.ViewModels;

namespace SwarmDeck.Desktop.Views;

public partial class TaskInspectorView : UserControl
{
    public TaskInspectorView()
    {
        InitializeComponent();
    }

    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is TaskInspectorViewModel vm)
        {
            vm.CloseCommand.Execute(null);
        }
    }

    private void OnDependencyChipPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is TaskInspectorViewModel vm &&
            sender is Control { DataContext: DependencyChipItem chip })
        {
            vm.OpenRelatedTaskCommand.Execute(chip.Code);
        }
    }

    private void OnClaimAgentChipPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is TaskInspectorViewModel vm &&
            sender is Control { DataContext: AgentItem agent })
        {
            vm.ClaimForAgentCommand.Execute(agent.Id);
        }
    }

    private void OnCommentKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is TaskInspectorViewModel vm)
        {
            vm.PostCommentCommand.Execute(null);
            e.Handled = true;
        }
    }
}
