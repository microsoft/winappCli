// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;

namespace WinApp.Cli.Commands;

internal static class SharedDevToolsOptions
{
    public static Option<string?> RootOption { get; } = new("--root")
    {
        Description = "Constrain execution to a live visual-tree root or subtree handle from DevTools inspect or Surface.list.",
    };

    public static Option<bool> AttachOption { get; } = new("--attach")
    {
        Description = "Authorize attaching DevTools if the target is not already attached.",
    };

    public static Option<bool> AllOption { get; } = new("--all")
    {
        Description = "Include framework and control-template elements, not just the ones your XAML or Reactor code created.",
    };

    public static Option<string?> FilterOption { get; } = new("--filter")
    {
        Description = "Keep only elements whose type, x:Name, Reactor component, key, or source file matches this text (ancestors are kept for context).",
    };

    public static Option<string?> PropertyOption { get; } = new("--property", "-p")
    {
        Description = "Dependency property name (e.g. Width, IsEnabled, Background).",
    };

    public static Option<string?> TypeOption { get; } = new("--type")
    {
        Description = "XAML type to create the value as (e.g. Double, Boolean, String, Thickness). Inferred from the value when omitted.",
    };

    public static Option<string?> ResourceOption { get; } = CreateResourceOption();

    public static Option<bool> ForceResourceOption { get; } = new("--force")
    {
        Description = "Allow a resource assignment when failure could lose the previous binding or theme updates.",
    };

    private static Option<string?> CreateResourceOption()
    {
        var option = new Option<string?>("--resource")
        {
            Description = "Assign the value as a resource key: theme for {ThemeResource key}, static for {StaticResource key}.",
        };
        option.AcceptOnlyFromAmong("theme", "static");
        return option;
    }
}
