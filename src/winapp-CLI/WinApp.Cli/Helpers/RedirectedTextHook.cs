// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Spectre.Console;
using Spectre.Console.Rendering;

namespace WinApp.Cli.Helpers;

/// <summary>
/// Keeps each text line whole when output goes to a file or another program. Spectre.Console otherwise
/// wraps text at the console width, or at 80 columns when there is no console.
/// Tables, panels, rules and help use the width for their layout, so they are left alone.
/// </summary>
internal sealed class RedirectedTextHook : IRenderHook
{
    public IEnumerable<IRenderable> Process(RenderOptions options, IEnumerable<IRenderable> renderables) =>
        renderables.Select(static renderable =>
            renderable is Markup or Text or Paragraph ? new UnwrappedText(renderable) : renderable);

    private sealed class UnwrappedText(IRenderable text) : IRenderable
    {
        public Measurement Measure(RenderOptions options, int maxWidth) => text.Measure(options, int.MaxValue);

        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth) => text.Render(options, int.MaxValue);
    }
}
