// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Reflection;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinApp.HotReload.Protocol;

namespace WinApp.DevTools.Managed.HotReload;

/// <summary>
/// PROTOTYPE (nmetulev/window-reload-proto): a save to a window's own markup or constructor, kept live. "content" loads
/// the window's markup again into the same window (its generated InitializeComponent, run again); "swap" creates the
/// window again with its constructor, where the old one was, and closes the old one; "hybrid" swaps when the
/// constructor changed and loads the content again otherwise. What the user had (typed text, the menu item, the
/// Frame's pages and stacks) is put back.
/// </summary>
internal static partial class Rebuild
{
    /// <summary>The windows to rebuild for this save, and how; or why the app restarts instead.</summary>
    private static (List<(Window Window, bool Swap, bool OnTop)> Windows, string? Restart) WindowsToRebuild(string? mode, List<string> constructors, List<MarkupPayload> markup)
    {
        var windows = new List<(Window, bool, bool)>();
        if (mode is null)
        {
            return (windows, null);
        }
        foreach (var window in LiveWindows())
        {
            var type = window.GetType();
            var markupChanged = markup.Any(m => m.Kind == "component" && m.ClassName == type.FullName);
            var constructorChanged = constructors.Contains(type.Name);
            var swap = mode is "swap" or "swap-top" ? markupChanged || constructorChanged : mode == "hybrid" && constructorChanged;
            if (swap && type.GetConstructor(Type.EmptyTypes) is null)
            {
                return (windows, $"{type.Name}'s constructor takes parameters, so winapp can't create the window again; it takes effect when the app restarts");
            }
            if (swap || markupChanged)
            {
                windows.Add((window, swap, mode == "swap-top"));
            }
        }
        return (windows, null);
    }

    /// <summary>Rebuilds one window; returns the note. <paramref name="recover"/> gets how to go back if the save then fails.</summary>
    private static async Task<string> RebuildWindowAsync(Window window, bool swap, bool onTop, List<Func<Task>> recover)
    {
        var clock = Stopwatch.StartNew();
        var name = window.GetType().Name;
        var content = window.Content;
        var state = content is null ? null : UiState.Take(content);
        var menus = Menus(content);
        var frames = Frames(content);
        if (!swap)
        {
            recover.Add(async () =>
            {
                LoadContent(window);
                await RestoreAsync(window, state, menus, frames);
            });
            LoadContent(window);
            await RestoreAsync(window, state, menus, frames);
            return $"{name}'s markup loaded again into the same window in {clock.ElapsedMilliseconds} ms; its constructor didn't run again";
        }
        var oldHwnd = Win32Interop.GetWindowFromWindowId(window.AppWindow.Id);
        var focused = GetForegroundWindow() == oldHwnd;
        var fresh = (Window)window.GetType().GetConstructor(Type.EmptyTypes)!.Invoke(BindingFlags.DoNotWrapExceptions, null, null, null);
        try
        {
            var old = window.AppWindow;
            fresh.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(old.Position.X, old.Position.Y, old.Size.Width, old.Size.Height));
            if (old.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized } && fresh.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Maximize();
            }
            if (onTop)
            {
                fresh.Activate();
            }
            else
            {
                // Shown just above the old window (not above the editor), not activated: the editor keeps the focus. WinUI
                // keeps a new window hidden until it has drawn, so it appears in one frame; the old one then closes under it.
                // Without Windows' open and close animations, the swap shows as one frame.
                NoTransitions(oldHwnd);
                NoTransitions(Win32Interop.GetWindowFromWindowId(fresh.AppWindow.Id));
                SetWindowPos(Win32Interop.GetWindowFromWindowId(fresh.AppWindow.Id), GetWindow(oldHwnd, 3 /* GW_HWNDPREV */), 0, 0, 0, 0, NoSize | NoMove | NoActivate);
                fresh.AppWindow.Show(activateWindow: false);
                StartBindings(fresh);
            }
            await RestoreAsync(fresh, state, menus, frames);
            await RenderedAsync();
            await RenderedAsync();
        }
        catch
        {
            Forget(fresh);
            fresh.Close();
            throw;
        }
        var moved = Repoint(window, fresh);
        Forget(window);
        window.Close();
        if (!onTop && focused)
        {
            fresh.Activate();
        }
        return $"{name} re-created in {clock.ElapsedMilliseconds} ms: its constructor ran again and its fields start over; size and position kept" +
            (moved.Count > 0 ? $"; {string.Join(", ", moved)} now point to the new window" : "");
    }

    /// <summary>The window's generated InitializeComponent again: its markup (at the URI the save wrote) loads onto it.</summary>
    private static void LoadContent(Window window)
    {
        var type = window.GetType();
        var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var bindings = type.GetField("Bindings", flags)?.GetValue(window);
        var extended = window.ExtendsContentIntoTitleBar;
        type.GetField("_contentLoaded", flags)!.SetValue(window, false);
        type.GetMethod("InitializeComponent", BindingFlags.Instance | BindingFlags.Public, Type.EmptyTypes)!.Invoke(window, BindingFlags.DoNotWrapExceptions, null, null, null);
        // The old compiled bindings stop following the old elements; the new ones start now (a window starts them as it activates).
        bindings?.GetType().GetMethod("StopTracking")?.Invoke(bindings, null);
        StartBindings(window);
        if (extended && TitleBarOf(window) is { } bar)
        {
            // The title bar element the app set is gone with the old content: its replacement, by type or name.
            window.SetTitleBar(bar);
        }
    }

    /// <summary>The window's compiled bindings start now; a window starts them as it activates.</summary>
    private static void StartBindings(Window window)
    {
        if (window.GetType().GetField("Bindings", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(window) is { } bindings)
        {
            bindings.GetType().GetMethod("Initialize")?.Invoke(bindings, null);
            bindings.GetType().GetMethod("Update")?.Invoke(bindings, null);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint relation);

    private static void NoTransitions(IntPtr window)
    {
        var on = 1;
        _ = DwmSetWindowAttribute(window, 3 /* DWMWA_TRANSITIONS_FORCEDISABLED */, ref on, sizeof(int));
    }

    private const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10;
    private static UIElement? TitleBarOf(Window window) =>
        Descendants(window.Content).OfType<UIElement>().FirstOrDefault(e => e.GetType().FullName == "Microsoft.UI.Xaml.Controls.TitleBar")
        ?? window.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(f => f.Name.Contains("TitleBar", StringComparison.OrdinalIgnoreCase) && typeof(UIElement).IsAssignableFrom(f.FieldType))
            .Select(f => f.GetValue(window) as UIElement).FirstOrDefault(e => e is not null);

    /// <summary>Each named NavigationView's selected menu item: its Tag, its Content and its place.</summary>
    private static List<(string Name, object? Tag, object? Content, int Index, int Count)> Menus(UIElement? content) =>
        [.. Descendants(content).Prepend(content!).OfType<NavigationView>().Where(n => n.Name.Length > 0 && n.SelectedItem is NavigationViewItem)
            .Select(n => (n.Name, ((NavigationViewItem)n.SelectedItem).Tag, ((NavigationViewItem)n.SelectedItem).Content, n.MenuItems.IndexOf(n.SelectedItem), n.MenuItems.Count))];

    private static List<(string Name, string Navigation)> Frames(UIElement? content) =>
        [.. Descendants(content).Prepend(content!).OfType<Frame>().Where(f => f.Name.Length > 0)
            .Select(f => (f.Name, Navigation: NavigationState(f))).Where(f => f.Navigation is not null).Select(f => (f.Name, f.Navigation!))];

    /// <summary>
    /// Puts back what the user had: the menu item (its handler opens its page, as a click would), then each Frame's
    /// pages and stacks, then the controls' values.
    /// </summary>
    private static async Task RestoreAsync(Window window, UiState.Snapshot? state, List<(string Name, object? Tag, object? Content, int Index, int Count)> menus, List<(string Name, string Navigation)> frames)
    {
        if (window.Content is not FrameworkElement root)
        {
            return;
        }
        await LoadedAsync(root);
        foreach (var (name, tag, content, index, count) in menus)
        {
            if (root.FindName(name) is NavigationView navigation)
            {
                var items = navigation.MenuItems.OfType<NavigationViewItem>().ToList();
                var item = items.FirstOrDefault(i => tag is not null && Equals(i.Tag, tag)) ?? items.FirstOrDefault(i => content is not null && Equals(i.Content, content))
                    ?? (navigation.MenuItems.Count == count && index >= 0 ? navigation.MenuItems[index] as NavigationViewItem : null);
                if (item is not null && !ReferenceEquals(navigation.SelectedItem, item))
                {
                    navigation.SelectedItem = item;
                    await YieldAsync(root.DispatcherQueue);
                }
            }
        }
        foreach (var (name, navigation) in frames)
        {
            if (root.FindName(name) is Frame frame && NavigationState(frame) != navigation)
            {
                frame.SetNavigationState(navigation, true);
                if (frame.BackStack.Count == 0)
                {
                    continue;
                }
                var current = frame.BackStack[^1];
                frame.BackStack.RemoveAt(frame.BackStack.Count - 1);
                Reopen(frame, current.SourcePageType, current.Parameter);
                await LoadedAsync(frame.Content as FrameworkElement);
            }
        }
        if (state is not null && UiState.Restore(root, state))
        {
            await YieldAsync(root.DispatcherQueue);
        }
        Watch(root);
    }

    /// <summary>The application's fields that held the old window now hold the new one; returns their names.</summary>
    private static List<string> Repoint(Window old, Window fresh)
    {
        var moved = new List<string>();
        for (var type = Application.Current.GetType(); type is not null && type != typeof(Application); type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                .Where(f => f.FieldType.IsInstanceOfType(fresh) && !f.IsLiteral))
            {
                var owner = field.IsStatic ? null : Application.Current;
                if (ReferenceEquals(field.GetValue(owner), old))
                {
                    field.SetValue(owner, fresh);
                    moved.Add($"{type.Name}.{(field.Name.StartsWith('<') ? field.Name[1..field.Name.IndexOf('>')] : field.Name)}");
                }
            }
        }
        return moved;
    }

    private static void Forget(Window window)
    {
        lock (s_windows)
        {
            s_windows.RemoveAll(w => !w.TryGetTarget(out var live) || ReferenceEquals(live, window));
        }
    }

    /// <summary>The next frame WinUI renders: the new window has drawn its content before the old one closes.</summary>
    private static Task RenderedAsync()
    {
        var rendered = new TaskCompletionSource();
        void OnRendering(object? sender, object e)
        {
            CompositionTarget.Rendering -= OnRendering;
            rendered.TrySetResult();
        }
        CompositionTarget.Rendering += OnRendering;
        return Task.WhenAny(rendered.Task, Task.Delay(1000));
    }
}
