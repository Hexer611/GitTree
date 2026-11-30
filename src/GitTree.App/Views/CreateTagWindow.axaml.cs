using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GitTree.App.ViewModels;

namespace GitTree.App.Views;

public partial class CreateTagWindow : Window
{
    public CreateTagWindow()
    {
        AvaloniaXamlLoader.Load(this);
        Opened += (_, _) =>
        {
            if (DataContext is CreateTagViewModel vm)
                vm.CloseRequested += Close;
            Dispatcher.UIThread.Post(() => this.FindControl<TextBox>("NameBox")?.Focus());
        };
    }
}
