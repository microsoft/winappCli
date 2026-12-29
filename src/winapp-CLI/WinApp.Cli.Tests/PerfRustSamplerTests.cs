// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using WinApp.Cli.Services.Performance;

namespace WinApp.Cli.Tests;

[TestClass]
public class PerfRustSamplerTests
{
    [TestMethod]
    [DataRow("my_app::count_primes", @"C:\app\src\main.rs", "my_app::count_primes")]
    [DataRow("my_app::count_primes::closure$0::closure$0", @"C:\app\src\main.rs", "my_app::count_primes")]
    [DataRow("my_app::load<alloc::string::String>", @"C:\app\src\main.rs", "my_app::load")]
    [DataRow("core::iter::adapters::filter::impl$3::count<my_app::count_primes::closure_env$0>", @"C:\app\src\main.rs", null)]
    [DataRow("windows_reactor::component::scope::render_view<my_app::Counter>", @"C:\app\src\main.rs", null)]
    [DataRow("serde::de::parse", @"C:\Users\me\.cargo\registry\src\index\serde\de.rs", null)]
    [DataRow("hashbrown::map::insert", @"/rustc/0ef1/library/hashbrown/map.rs", null)]
    [DataRow("my_app::count_primes", null, null)]
    public void AppFunction_KeepsOnlyTheAppsOwnCode(string symbol, string? file, string? expected) =>
        Assert.AreEqual(expected, PerfRustSampler.AppFunction(symbol, file, f => f.StartsWith(@"C:\", StringComparison.Ordinal)));

    [TestMethod]
    [DataRow("/rustc/ab12/library Microsoft.UI.Xaml.Window", true)]
    [DataRow("/rustc/ab12/library", false, DisplayName = "Rust without WinUI, like Node.js")]
    [DataRow("Microsoft.UI.Xaml.Window", false, DisplayName = "WinUI without Rust")]
    public void IsRustWinUI_NeedsBoth(string content, bool expected)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, new string('x', 1024 * 1024 - 4) + content);
            Assert.AreEqual(expected, PerfRustSampler.IsRustWinUI(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [TestMethod]
    public void Rank_AddsUpTimeInsideTheRange_SlowestFirst()
    {
        var data = new PerfRustSamples(null, [new("app::fast", "main.rs", 3), new("app::slow", "main.rs", 9)],
            [new(10, 10, 0), new(20, 10, 1), new(30, 15, 1), new(900, 100, 0)]);

        var ranked = PerfRustSummary.Rank(data, qpc => qpc, new PerfRange(0, 100));

        Assert.AreSequenceEqual(new PerfRustFunctionTime[] { new("app::slow", "main.rs:9", 25, 2), new("app::fast", "main.rs:3", 10, 1) }, ranked);
    }
}
