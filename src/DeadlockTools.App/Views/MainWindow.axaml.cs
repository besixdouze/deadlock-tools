using Avalonia.Controls;
using Avalonia.Input;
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

        // Ctrl+1 and up switch pages, F1 opens Help, Escape leaves a hero or prop for its list. Help lists them.
        if (e.KeyModifiers == KeyModifiers.Control && e.Key >= Key.D1 && e.Key - Key.D1 < main.NavItems.Count && !main.IsFirstRun)
        {
            main.SelectedNav = main.NavItems[e.Key - Key.D1];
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
