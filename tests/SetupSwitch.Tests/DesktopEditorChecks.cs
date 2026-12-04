using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SetupSwitch.App.ViewModels;
using SetupSwitch.Core;
using DataGrid = System.Windows.Controls.DataGrid;
using ComboBox = System.Windows.Controls.ComboBox;
using Button = System.Windows.Controls.Button;
using System.Windows.Input;

namespace SetupSwitch.Tests;

// Runs against the real WPF templates in the isolated desktop helper's library.
internal static class DesktopEditorChecks
{
    public static async Task RunAsync(SetupSwitch.App.MainWindow window, MainViewModel model)
    {
        await model.ProfilesCommand.ExecuteAsync();
        await model.EditCommand.ExecuteAsync();
        model.SelectedProfile = model.Profiles[0];
        window.UpdateLayout();
        var grid = Descendants<DataGrid>(window).Single(g => AutomationProperties.GetName(g) == "Application rules");
        var first = model.Draft!.Rules[0];
        grid.SelectedItem = first;
        grid.ScrollIntoView(first);
        window.UpdateLayout();
        Assert.Same(first, model.SelectedRule);
        var row = (DataGridRow)grid.ItemContainerGenerator.ContainerFromItem(first);
        var action = Descendants<ComboBox>(row).Single(c => AutomationProperties.GetName(c) == "Activation action");
        var priority = Descendants<ComboBox>(row).Single(c => AutomationProperties.GetName(c) == "Process priority");
        Assert.True(action.IsVisible && action.IsEnabled && priority.IsVisible && priority.IsEnabled);
        window.Activate();
        Assert.True(action.Focus());
        for (var step = 0; step < 4 && !priority.IsKeyboardFocusWithin; step++)
        {
            var focused = Assert.IsAssignableFrom<UIElement>(Keyboard.FocusedElement);
            Assert.True(focused.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
        }
        Assert.True(priority.IsKeyboardFocusWithin, "Tab navigation must reach the adjacent priority dropdown.");
        priority.IsDropDownOpen = true;
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        Assert.True(priority.IsDropDownOpen);
        var option = (ComboBoxItem)priority.ItemContainerGenerator.ContainerFromIndex(0);
        Assert.True(option.IsVisible && option.IsEnabled);
        priority.IsDropDownOpen = false;
        action.SelectedItem = ActivationAction.Launch;
        priority.SelectedValue = ProcessPriority.AboveNormal;
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        Assert.Equal(ActivationAction.Launch, first.Action);
        Assert.Equal(ProcessPriority.AboveNormal, first.Priority);
        priority.SelectedIndex = 0;
        Assert.Null(first.Priority);
        Assert.Equal("Leave unchanged", ((PriorityOption)priority.SelectedItem).Name);
        action.SelectedItem = ActivationAction.None;
        priority.SelectedValue = ProcessPriority.BelowNormal;

        // Make one slot available in this 100-rule fixture, then remove a newly added blank rule.
        var last = model.Draft.Rules.Last();
        grid.SelectedItem = last;
        var remove = Descendants<Button>(window).Single(b => Equals(b.Content, "Remove selected rule"));
        Assert.True(remove.IsVisible && remove.IsEnabled);
        remove.Command.Execute(null);
        Assert.DoesNotContain(last, model.Draft.Rules);
        await model.AddRuleCommand.ExecuteAsync();
        Assert.Equal("", model.SelectedRule!.ExecutablePath);
        remove.Command.Execute(null);
        Assert.Equal(99, model.Draft.Rules.Count);
        model.Draft.AddRule(last);
        await model.SaveCommand.ExecuteAsync();
        Assert.Equal(100, model.SelectedProfile!.Profile.Rules.Length);
        Assert.Equal(ActivationAction.None, model.SelectedProfile.Profile.Rules[0].Action);
        Assert.Equal(ProcessPriority.BelowNormal, model.SelectedProfile.Profile.Rules[0].Priority);

        // DisplayMemberPath must also render the selected value, not its CLR type name.
        await model.SettingsCommand.ExecuteAsync();
        await model.AddDisplayMappingCommand.ExecuteAsync();
        var mapping = model.SelectedDisplayMapping!;
        mapping.SourceKey = DisplayMappingDraft.Other;
        mapping.TargetProfileId = model.Profiles[1].Profile.Id;
        const string displayPath = @"\\?\DISPLAY#EDITOR-FIXTURE";
        model.Displays.Add(new(displayPath, "Fixture monitor", true));
        mapping.DevicePath = displayPath;
        window.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        var mappings = Descendants<DataGrid>(window).Single(g => AutomationProperties.GetName(g) == "Display profile mappings");
        mappings.ScrollIntoView(mapping);
        window.UpdateLayout();
        var mappingRow = (DataGridRow)mappings.ItemContainerGenerator.ContainerFromItem(mapping);
        var source = Descendants<ComboBox>(mappingRow).Single(c => AutomationProperties.GetName(c) == "Source profile");
        var monitor = Descendants<ComboBox>(mappingRow).Single(c => AutomationProperties.GetName(c) == "Connecting monitor");
        Assert.Contains(Descendants<TextBlock>(source), text => text.Text == "Every other active profile");
        Assert.Contains(Descendants<TextBlock>(monitor), text => text.Text == "Fixture monitor · Connected");
        mapping.SourceKey = DisplayMappingDraft.Inactive;
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        Assert.Contains(Descendants<TextBlock>(source), text => text.Text == "No profile active");
        await model.RemoveDisplayMappingCommand.ExecuteAsync();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
