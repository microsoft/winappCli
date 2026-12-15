// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Xml.Linq;

namespace WinApp.HotReload.Tests;

[TestClass]
public sealed class XamlCompilerTests
{
    [TestMethod]
    public void NamesAreTheElementsWithFieldsNotThoseInTemplates()
    {
        var document = XDocument.Parse("""
            <Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <StackPanel x:Name="Panel">
                    <TextBox Name="NoteBox" />
                    <ListView>
                        <ListView.ItemTemplate>
                            <DataTemplate><TextBlock x:Name="ItemName" /></DataTemplate>
                        </ListView.ItemTemplate>
                    </ListView>
                </StackPanel>
            </Page>
            """);

        CollectionAssert.AreEquivalent(new[] { "Panel", "NoteBox" }, XamlCompiler.Names(document).ToArray());
    }

    [TestMethod]
    public void LibraryCodeChangesOnlyWhenItsCodeDoesNotJustItsCommentsOrChecksum()
    {
        var built = Path.Combine(Path.GetTempPath(), $"Badge-{Guid.NewGuid():N}.g.cs");
        File.WriteAllText(built, "#pragma checksum \"Badge.xaml\" \"{8829d00f}\" \"AAAA\"\nclass Badge\n{\n    // Badge.xaml line 4\n    void Connect() { }\n}\n");
        try
        {
            var moved = "#pragma checksum \"Badge.xaml\" \"{8829d00f}\" \"BBBB\"\nclass Badge\n{\n    // Badge.xaml line 5\n    void Connect() { }\n}\n";
            var connected = "#pragma checksum \"Badge.xaml\" \"{8829d00f}\" \"CCCC\"\nclass Badge\n{\n    void Connect() { Connect(); }\n}\n";

            Assert.IsNull(XamlCompiler.CodeChanged(new Dictionary<string, string> { [built] = moved }));
            Assert.AreEqual(built, XamlCompiler.CodeChanged(new Dictionary<string, string> { [built] = connected }));
            Assert.AreEqual(built + "x", XamlCompiler.CodeChanged(new Dictionary<string, string> { [built + "x"] = moved }));
        }
        finally
        {
            File.Delete(built);
        }
    }

    [TestMethod]
    public void AnErrorInGeneratedCodeIsAtTheXamlLineThatMadeIt()
    {
        const string generated = """
            case 14: // ContactsPage.xaml line 21
            {
                this.WaveButton = global::WinRT.CastExtensions.As<global::Microsoft.UI.Xaml.Controls.Button>(target);
                ((global::Microsoft.UI.Xaml.Controls.Button)this.WaveButton).Click += this.OnWave;
            }
            """;

        Assert.AreEqual(21, XamlCompiler.XamlLine(generated, 4));
        Assert.IsNull(XamlCompiler.XamlLine("class Page {}", 1));
    }

    [TestMethod]
    public void AnErrorInXBindPathCodeIsAtTheLineOfTheBindingItReaches()
    {
        const string generated = """
            private void Update_Vm_Selected_Name(global::System.String obj, int phase)
            {
                // ContactsPage.xaml line 38
                global::Microsoft.UI.Xaml.Markup.XamlBindingHelper.SetPropertyFromString(this.obj7, obj);
            }
            private void Update_Goals(global::TodoBench.GoalVm obj, int phase)
            {
                this.Update_Goals_Goal(obj.Goal, phase);
            }
            private void Update_Goals_Goal(global::System.String obj, int phase)
            {
                // ContactsPage.xaml line 25
            }
            """;

        Assert.AreEqual(25, XamlCompiler.XamlLine(generated, 8));
        Assert.AreEqual(38, XamlCompiler.XamlLine(generated, 4));
    }

    [TestMethod]
    public void Pass1RunsOnlyForChangesItsCodeIsMadeFrom()
    {
        static string Xaml(string body, string page = "MainPage") => $"""
            <Page x:Class="App.{page}" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <StackPanel x:Name="Panel">{body}</StackPanel>
            </Page>
            """;
        static string? Shape(string body) => XamlCompiler.Pass1Shape(Xaml(body));
        var shape = Shape("""<TextBlock Text="Hello" />""");

        foreach (var same in new[] { """<TextBlock Text="Bye" Margin="8" />""", """<TextBlock Text="Hello" /><Button Click="OnClick" />""" })
        {
            Assert.AreEqual(shape, Shape(same), same);
        }
        foreach (var changed in new[] { """<TextBlock x:Name="Greeting" />""", """<Button Name="Panel2" />""", """<TextBlock Text="{x:Bind Title}" />""",
            """<TextBlock x:Load="False" />""", """<TextBlock><TextBlock.Text>{x:Bind Title}</TextBlock.Text></TextBlock>""" })
        {
            Assert.AreNotEqual(shape, Shape(changed), changed);
        }
        Assert.AreNotEqual(shape, XamlCompiler.Pass1Shape(Xaml("""<TextBlock Text="Hello" />""", "OtherPage")));
        Assert.IsNull(XamlCompiler.Pass1Shape("<Page"));
    }
}
