using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Lapis.Launcher.Plugins.Extensions;
using Lapis.Launcher.Services;
using Lapis.Launcher.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Lapis.Launcher.Views;

public partial class ShellView : UserControl
{
    private ChatWindow? _chatWindow;
    private ShellViewModel? _previousVm;
    private System.ComponentModel.PropertyChangedEventHandler? _chatPropertyChangedHandler;

    public ShellView()
    {
        InitializeComponent();

        // Content templates come from the shared view registry (seeded with the built-in mappings and
        // extendable by plugins) rather than inline XAML DataTemplates.
        var registry = App.Services?.GetService<Lapis.Launcher.Plugins.IViewRegistry>();
        if (registry != null)
            ContentHost.DataTemplates.Add(registry.AsDataTemplate());

        AppendFooterExtensions();

        KeyDown += OnKeyDown;

        DataContextChanged += (_, _) =>
        {
            if (_previousVm != null)
            {
                _previousVm.OpenChatRequested -= OnOpenChatRequested;
                _previousVm.ChatMessageReceivedWhileInactive -= OnChatMessageReceivedWhileInactive;
            }

            if (DataContext is ShellViewModel vm)
            {
                vm.OpenChatRequested += OnOpenChatRequested;
                vm.ChatMessageReceivedWhileInactive += OnChatMessageReceivedWhileInactive;
                _previousVm = vm;
            }
        };
    }

    /// <summary>
    /// Renders any plugin footer controls (via <see cref="IFooterExtension"/>) to the
    /// left of the chat button, ordered by their declared <c>Order</c>. A failing extension is
    /// skipped so the built-in footer still renders.
    /// </summary>
    private void AppendFooterExtensions()
    {
        var extensions = App.Services?
            .GetServices<IFooterExtension>()
            .OrderBy(c => c.Order)
            .ToList();

        if (extensions == null || extensions.Count == 0)
            return;

        foreach (var extension in extensions)
        {
            try
            {
                FooterPluginItems.Children.Add(extension.BuildContent());
            }
            catch
            {
                // A misbehaving plugin must not break the shell footer.
            }
        }
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !e.Handled)
        {
            var nav = App.Services.GetService<INavigationService>();
            if (nav is { CanGoBack: true })
            {
                nav.GoBack();
                e.Handled = true;
            }
        }
    }

    private void OnOpenChatRequested(object? sender, System.EventArgs e)
    {
        if (DataContext is not ShellViewModel vm)
            return;

        if (_chatWindow == null)
        {
            _chatWindow = new ChatWindow
            {
                DataContext = vm.Chat,
            };

            // Wire scroll-to-bottom when new messages arrive in the active thread
            _chatPropertyChangedHandler = (_, args) =>
            {
                if (args.PropertyName == nameof(ChatWindowViewModel.SelectedThread))
                    _chatWindow?.ScrollToBottom();
            };
            vm.Chat.PropertyChanged += _chatPropertyChangedHandler;

            _chatWindow.Closed += (_, _) =>
            {
                if (_chatPropertyChangedHandler != null)
                    vm.Chat.PropertyChanged -= _chatPropertyChangedHandler;
                _chatPropertyChangedHandler = null;
                _chatWindow = null;
            };
        }

        if (_chatWindow.IsVisible)
        {
            // Restored first: Activate alone leaves a minimized window on the taskbar
            if (_chatWindow.WindowState == WindowState.Minimized)
                _chatWindow.WindowState = WindowState.Normal;

            _chatWindow.Activate();
        }
        else
            _chatWindow.Show();
    }

    /// <summary>
    /// Flashes the taskbar button of the chat window when it's open, otherwise the launcher's,
    /// rather than pulling either in front of whatever the user is doing
    /// </summary>
    private void OnChatMessageReceivedWhileInactive(object? sender, EventArgs e) =>
        App.Services?.GetService<TaskbarAttentionService>()?.Flash(_chatWindow is { IsVisible: true } ? _chatWindow : null);
}
