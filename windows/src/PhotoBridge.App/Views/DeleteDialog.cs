using System.Windows;
using System.Windows.Controls;
using PhotoBridge.App.Services;
using PhotoBridge.Core;

namespace PhotoBridge.App.Views;

public enum DeleteChoice { Cancel, FromPc, FromDrive, Everywhere }

/// <summary>
/// The only way to delete. "Cancel" is the default button (Enter) and also Esc, so a stray key press
/// never deletes. Warns when an image has no other copy. Files go to the Recycle Bin.
/// </summary>
public static class DeleteDialog
{
    public static DeleteChoice Ask(Window? owner, IReadOnlyList<CompareItem> items)
    {
        int pc = items.Count(i => i.Pc is not null);
        int drive = items.Count(i => i.Drive is not null);
        int both = items.Count(i => i.Status == MatchStatus.Both);
        int onlyPc = items.Count(i => i.Status == MatchStatus.PcOnly);
        int onlyDrive = items.Count(i => i.Status == MatchStatus.DriveOnly);
        bool driveNoBin = items.Any(i => i.Drive is { } d && !RecycleBin.IsSupported(d.Path));

        var choice = DeleteChoice.Cancel;
        var window = new Window
        {
            Title = "Delete",
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };

        var panel = new StackPanel { Margin = new Thickness(22), MaxWidth = 460 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Delete {items.Count:N0} {(items.Count == 1 ? "item" : "items")}?",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        });
        var info = new List<string> { "Files are moved to the Recycle Bin, so you can restore them." };
        if (onlyPc > 0) info.Add($"⚠ {onlyPc:N0} of these are NOT on the drive. Deleting them from the PC removes your only copy.");
        if (onlyDrive > 0) info.Add($"⚠ {onlyDrive:N0} of these are NOT on the PC. Deleting them from the drive removes your only copy.");
        if (driveNoBin) info.Add("This drive has no Recycle Bin, so PhotoBridge will not delete files from it (they are skipped).");
        panel.Children.Add(new TextBlock { Text = string.Join("\n\n", info), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) });

        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        void Add(string text, DeleteChoice value, bool isDefault = false, bool isCancel = false)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 6), IsDefault = isDefault, IsCancel = isCancel };
            b.Click += (_, _) => { choice = value; window.Close(); };
            buttons.Children.Add(b);
        }
        if (pc > 0) Add($"Delete {pc:N0} from PC", DeleteChoice.FromPc);
        if (drive > 0) Add($"Delete {drive:N0} from Drive", DeleteChoice.FromDrive);
        if (both > 0 && pc > 0 && drive > 0) Add("Delete Everywhere", DeleteChoice.Everywhere);
        Add("Cancel", DeleteChoice.Cancel, isDefault: true, isCancel: true);
        panel.Children.Add(buttons);

        window.Content = panel;
        window.ShowDialog();
        return choice;
    }
}
