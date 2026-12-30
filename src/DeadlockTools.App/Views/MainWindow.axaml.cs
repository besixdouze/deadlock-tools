using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DeadlockTools.App.Services;
using DeadlockTools.App.Theme;
using DeadlockTools.App.ViewModels;

namespace DeadlockTools.App.Views;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Page.PageTransition = Motion.PageTransition();
        // A row that starts a group of pages shows a line above it (Styles.axaml, ListBox.nav).
        Nav.ContainerPrepared += (_, e) =>
            e.Container.Classes.Set("groupstart", Nav.Items[e.Index] is NavItem { StartsGroup: true });
        Nav.Tapped += (_, e) =>
        {
            if (DataContext is MainViewModel main && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is NavItem item)
            {
                main.ChoosePage(item);
            }
        };
        ClipboardService.Attach(this);
        DialogService.Attach(this);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || DataContext is not MainViewModel main)
        {
            return;
        }

        // Ctrl+1 to Ctrl+9 and Ctrl+0 switch pages, Ctrl+comma opens Settings, F1 opens Help, Escape leaves a hero or prop for its list. Help lists them.
        // 0 stands after 9 on the keyboard: it is the tenth page.
        var place = e.Key == Key.D0 ? 9 : e.Key - Key.D1;
        if (e.KeyModifiers == KeyModifiers.Control && place >= 0 && place < main.NavItems.Count && place <= 9 && !main.IsFirstRun)
        {
            main.ChoosePage(main.NavItems[place]);
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma && e.KeyModifiers == KeyModifiers.Control && !main.IsFirstRun)
        {
            main.ShowPage(main.Settings);
            e.Handled = true;
        }
        else if (e.Key == Key.F1 && !main.IsFirstRun)
        {
            main.ShowPage(main.Help);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && main.CurrentPage is HeroViewModel)
        {
            main.BackToList();
            e.Handled = true;
        }
    }
}
