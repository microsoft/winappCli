// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using Microsoft.UI.Xaml.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace WinApp.DevTools.Managed.Tests;

[TestClass]
public sealed class BindingDiagnosisTests
{
    private sealed class Source
    {
        public string Value => "healthy";
        public string StaleTitle => "NEW-NOT-NOTIFIED";
        public Source? Child => null;
        public string Explodes => throw new InvalidOperationException("getter failed");
    }

    private sealed class Converter(object? parameter, string language, bool throws) : IValueConverter
    {
        public object Convert(object value, Type targetType, object actualParameter, string actualLanguage)
        {
            if (throws || !Equals(parameter, actualParameter) || language != actualLanguage)
                throw new InvalidOperationException("Incorrect converter context");
            return value;
        }

        public object ConvertBack(object value, Type targetType, object actualParameter, string actualLanguage)
            => throw new NotSupportedException();
    }

    private static string Walk(object? parameter, string language, IValueConverter? converter,
        string path = nameof(Source.Value), object? source = null, string mode = "OneWay", string kind = "{Binding}")
        => BindingDiagnosis.Evaluate(path, source ?? new Source(), "Source", kind, mode,
            typeof(string), "Text", () => "healthy", converter, parameter, language);

    [TestMethod]
    [DataRow("2", "fr-FR")]
    [DataRow("2", "")]
    [DataRow(null, "de-DE")]
    [DataRow(null, "")]
    public void WalkerUsesActualConverterContext(string? parameter, string language)
    {
        var converter = new Converter(parameter, language, false);
        Assert.AreEqual("healthy", converter.Convert("healthy", typeof(string), parameter!, language));
        using var result = JsonDocument.Parse(Walk(parameter, language, converter));
        Assert.AreEqual("evaluated", result.RootElement.GetProperty("state").GetString(), result.RootElement.ToString());
    }

    [TestMethod]
    public void ActualConverterExceptionRemainsAFault()
    {
        using var result = JsonDocument.Parse(Walk("2", "fr-FR", new Converter("2", "fr-FR", true)));
        Assert.AreEqual("threw", result.RootElement.GetProperty("state").GetString());
    }

    [TestMethod]
    public void NoConverterStillWalksTheSource()
    {
        using var result = JsonDocument.Parse(Walk(null, "", null));
        Assert.AreEqual("evaluated", result.RootElement.GetProperty("state").GetString());
    }

    // CheckBox.IsChecked is bool?; it boxes to bool, which has no Value property, yet x:Bind compiles '.Value' against
    // the declared Nullable<bool>.
    private sealed class NullableSource
    {
        public bool? IsChecked { get; set; } = true;
        public bool? Unset { get; set; }
        public NullableSource Alpha => this;
    }

    [TestMethod]
    [DataRow("Alpha.IsChecked.Value", "evaluated")]
    [DataRow("Alpha.IsChecked.HasValue", "evaluated")]
    [DataRow("Alpha.Unset.HasValue", "evaluated")]
    [DataRow("Alpha.Unset.Value", "null-link")]
    [DataRow("Alpha.IsChecked.Missing", "bad-segment")]
    public void NullableValueAndHasValue_FollowTheDeclaredType(string path, string state)
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate(path, new NullableSource(), "Source", "{x:Bind}",
            "OneWay", typeof(bool), "IsEnabled", () => true));
        Assert.AreEqual(state, result.RootElement.GetProperty("state").GetString(), result.RootElement.ToString());
    }

    [TestMethod]
    [DataRow("People[1].Title", "{Binding}")]
    [DataRow("FormatTitle(Vm.Title)", "{x:Bind}")]
    [DataRow("(Grid.Row)", "{Binding}")]
    [DataRow("Vm..Title", "{x:Bind}")]
    public void UnsupportedSyntaxNeverInventsAMissingMember(string path, string kind)
    {
        using var result = JsonDocument.Parse(Walk(null, "", null, path, kind: kind));
        Assert.AreEqual("unavailable", result.RootElement.GetProperty("state").GetString());
        Assert.AreEqual(path, result.RootElement.GetProperty("path").GetString());
        Assert.Contains("syntax", result.RootElement.GetProperty("reason").GetString()!);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(".")]
    public void PathlessConverterStillExecutes(string path)
    {
        using var result = JsonDocument.Parse(Walk("2", "fr-FR", new Converter("2", "fr-FR", true), path, 7));
        Assert.AreEqual("threw", result.RootElement.GetProperty("state").GetString());
    }

    [TestMethod]
    [DataRow("OneWay", "{Binding}")]
    [DataRow("OneWay", "{x:Bind}")]
    [DataRow("OneTime", "{Binding}")]
    [DataRow("OneTime", "{x:Bind}")]
    public void ValueObservationsDoNotClaimFreshnessOrMissingNotifications(string mode, string kind)
    {
        using var result = JsonDocument.Parse(Walk(null, "", null, nameof(Source.StaleTitle), mode: mode, kind: kind));
        var answer = result.RootElement;
        Assert.AreEqual("evaluated", answer.GetProperty("state").GetString());
        Assert.AreEqual("NEW-NOT-NOTIFIED", answer.GetProperty("sourceValue").GetString());
        Assert.AreEqual("healthy", answer.GetProperty("targetValue").GetString());
        Assert.Contains("not checked", answer.GetProperty("reason").GetString()!);
    }

    [TestMethod]
    [DataRow("Missing", "bad-segment")]
    [DataRow("Child.Value", "null-link")]
    [DataRow("Explodes", "threw")]
    public void SimplePathFaultsRemainUseful(string path, string state)
    {
        using var result = JsonDocument.Parse(Walk(null, "", null, path));
        Assert.AreEqual(state, result.RootElement.GetProperty("state").GetString());
    }

    private sealed class PrivateSource
    {
#pragma warning disable CS0414, IDE0052
        private readonly string cachedModels = "private";
#pragma warning restore CS0414, IDE0052
    }

    [TestMethod]
    public void CompiledBindingReachesNonPublicMembersButRuntimeBindingDoesNot()
    {
        using var compiled = JsonDocument.Parse(Walk(null, "", null, "cachedModels", new PrivateSource(), kind: "{x:Bind}"));
        Assert.AreEqual("evaluated", compiled.RootElement.GetProperty("state").GetString(), compiled.RootElement.ToString());
        Assert.AreEqual("private", compiled.RootElement.GetProperty("sourceValue").GetString());
        using var runtime = JsonDocument.Parse(Walk(null, "", null, "cachedModels", new PrivateSource()));
        Assert.AreEqual("bad-segment", runtime.RootElement.GetProperty("state").GetString());
        Assert.Contains("no public property or field", runtime.RootElement.GetProperty("reason").GetString()!);
    }

    private sealed class FormattingConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) => $"formatted:{value}";
        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }

    [TestMethod]
    public void PathlessConverterObservationsKeepInputAndOutputSeparate()
    {
        using var result = JsonDocument.Parse(Walk(null, "", new FormattingConverter(), "", 7));
        Assert.AreEqual("evaluated", result.RootElement.GetProperty("state").GetString());
        Assert.AreEqual("7", result.RootElement.GetProperty("sourceValue").GetString());
        Assert.AreEqual("formatted:7", result.RootElement.GetProperty("resolvedValue").GetString());
        Assert.AreEqual("healthy", result.RootElement.GetProperty("targetValue").GetString());
    }

    [TestMethod]
    [DataRow("Password", "Value")]
    [DataRow("Text", "Password")]
    public void SecretsAreRedactedOnEitherSideOfTheBinding(string targetProperty, string sourcePath)
    {
        var source = new SecretSource();
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate(sourcePath, source, "Source", "{Binding}", "TwoWay",
            typeof(string), targetProperty, () => "hunter2"));
        Assert.AreEqual("evaluated", result.RootElement.GetProperty("state").GetString());
        Assert.IsFalse(result.RootElement.GetRawText().Contains("hunter2", StringComparison.Ordinal), result.RootElement.GetRawText());
        Assert.AreEqual("<redacted>", result.RootElement.GetProperty("resolvedValue").GetString());
        Assert.IsTrue(result.RootElement.GetProperty("redacted").GetBoolean());
    }

    private sealed class SecretSource
    {
        public string Value { get; } = "hunter2";

        public string Password { get; } = "hunter2";
    }

    private sealed record Login(string User, string Password);

    private sealed class AccountSource
    {
        public Login Account { get; } = new("ada", "hunter2");
    }

    [TestMethod]
    public void AValueWhoseTypeHoldsAPasswordIsRedacted()
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate("Account", new AccountSource(), "Source", "{Binding}", "OneWay",
            typeof(object), "Tag", () => new Login("ada", "hunter2")));
        Assert.AreEqual("evaluated", result.RootElement.GetProperty("state").GetString());
        Assert.IsFalse(result.RootElement.GetRawText().Contains("hunter2", StringComparison.Ordinal), result.RootElement.GetRawText());
        Assert.AreEqual("<redacted>", result.RootElement.GetProperty("targetValue").GetString());
        Assert.IsTrue(result.RootElement.GetProperty("redacted").GetBoolean());
    }

    private abstract record AuthState;

    private sealed record SignedIn(string User, string Password) : AuthState;

    private sealed record AppState(AuthState Auth, int Count);

    private sealed class StateSource
    {
        public AppState State { get; } = new(new SignedIn("ada", "hunter2"), 1);
    }

    [TestMethod]
    public void AValueThatPrintsAPasswordOfADerivedRecordIsRedacted()
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate("State", new StateSource(), "Source", "{Binding}", "OneWay",
            typeof(object), "Tag", () => new AppState(new SignedIn("ada", "hunter2"), 1)));
        Assert.IsFalse(result.RootElement.GetRawText().Contains("hunter2", StringComparison.Ordinal), result.RootElement.GetRawText());
        Assert.IsTrue(result.RootElement.GetProperty("redacted").GetBoolean());
    }

    [TestMethod]
    public void UnreadableTargetIsDisclosedWithoutChangingPathObservation()
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate("Value", new Source(), "Source", "{Binding}", "OneWay",
            typeof(string), "Text", () => throw new InvalidOperationException("target unavailable")));
        Assert.AreEqual("evaluated", result.RootElement.GetProperty("state").GetString());
        Assert.Contains("target unavailable", result.RootElement.GetProperty("targetUnavailable").GetString()!);
        Assert.IsFalse(result.RootElement.TryGetProperty("targetValue", out _));
    }

    [TestMethod]
    public void NullAndDifferentClrTypeRemainObservationsNotDeliveryFailures()
    {
        using var nullResult = JsonDocument.Parse(BindingDiagnosis.Evaluate("", null, "Source", "{Binding}", "OneTime",
            typeof(string), "Text", () => "TargetNullValue"));
        Assert.AreEqual("evaluated", nullResult.RootElement.GetProperty("state").GetString());
        Assert.AreEqual("(null)", nullResult.RootElement.GetProperty("sourceValue").GetString());
        using var typeResult = JsonDocument.Parse(Walk(null, "", null, "", 7));
        Assert.AreEqual("silent", typeResult.RootElement.GetProperty("state").GetString());
        Assert.AreEqual("Int32", typeResult.RootElement.GetProperty("resolvedType").GetString());
        Assert.AreEqual("healthy", typeResult.RootElement.GetProperty("targetValue").GetString());
    }

    [TestMethod]
    [DataRow("")]
    [DataRow(".")]
    public void PathlessSourceStillReceivesTypeEvaluation(string path)
    {
        using var result = JsonDocument.Parse(Walk(null, "", null, path, "whole-source"));
        Assert.AreEqual("evaluated", result.RootElement.GetProperty("state").GetString());
        Assert.AreEqual("whole-source", result.RootElement.GetProperty("sourceValue").GetString());
    }

    private enum Shade { Light, Dark }

    [TestMethod]
    public void WriteSourceUndoTextRoundTripsTheSourceValue()
    {
        Assert.AreEqual("Draft", BindingDiagnosis.SourceUndoText("Draft", typeof(string)));
        Assert.AreEqual("", BindingDiagnosis.SourceUndoText("", typeof(string)));
        Assert.AreEqual("0.1", BindingDiagnosis.SourceUndoText(0.1, typeof(double)));
        Assert.AreEqual("42", BindingDiagnosis.SourceUndoText(42, typeof(int?)));
        Assert.AreEqual("True", BindingDiagnosis.SourceUndoText(true, typeof(bool)));
        Assert.AreEqual("Dark", BindingDiagnosis.SourceUndoText(Shade.Dark, typeof(Shade)));
        Assert.IsNull(BindingDiagnosis.SourceUndoText(null, typeof(string)), "null has no text form to write back");
        Assert.IsNull(BindingDiagnosis.SourceUndoText(new object(), typeof(object)), "an object cannot be written back as text");
    }

    [TestMethod]
    public void SourceBeforeTextDecodesToTheExactSourceValue()
    {
        const string original = "first\r\nsecond\titem \"quoted\" \\ \u0001";
        using var decoded = JsonDocument.Parse("\"" + BindingDiagnosis.JsonText(original) + "\"");
        Assert.AreEqual(original, decoded.RootElement.GetString());
    }

    private sealed class SelectionSource
    {
        public Login? Selected { get; set; }
    }

    [TestMethod]
    public void AMemberThatIsNullNowIsRedactedWhenItsDeclaredTypeHoldsAPassword()
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate("Selected", new SelectionSource(), "Source", "{Binding}", "OneWay",
            typeof(string), "Text", () => ""));
        Assert.IsTrue(result.RootElement.GetProperty("redacted").GetBoolean(), result.RootElement.GetRawText());
    }

    private sealed class CredentialSource
    {
        public Dictionary<string, string> Creds { get; } = new() { ["User"] = "ada", ["Password"] = "hunter2" };
        public Dictionary<string, string> Labels { get; } = new() { ["Title"] = "Home" };
        public List<KeyValuePair<string, string>> Pairs { get; } = [new("DbPassword", "hunter2")];
        public List<object> Logins { get; } = [new Login("ada", "hunter2")];
        public Dictionary<string, object> ById { get; } = new() { ["1"] = new Login("ada", "hunter2") };
        public List<object> Names { get; } = ["ada", 7];
    }

    [TestMethod]
    [DataRow("Creds")]
    [DataRow("Creds.Values")]
    [DataRow("Pairs")]
    [DataRow("Logins")]
    [DataRow("ById")]
    public void ADictionaryKeyedPasswordIsRedacted_EvenThroughOneOfItsMembers(string path)
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate(path, new CredentialSource(), "Source", "{Binding}", "OneWay",
            typeof(object), "ItemsSource", () => null));
        Assert.IsTrue(result.RootElement.GetProperty("redacted").GetBoolean(), result.RootElement.GetRawText());
        Assert.IsFalse(result.RootElement.GetRawText().Contains("hunter2", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("Labels")]
    [DataRow("Names")]
    public void ADictionaryWithoutAPasswordKeyIsShown(string path)
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate(path, new CredentialSource(), "Source", "{Binding}", "OneWay",
            typeof(object), "ItemsSource", () => null));
        Assert.IsFalse(result.RootElement.TryGetProperty("redacted", out _), result.RootElement.GetRawText());
    }

    [TestMethod]
    [DataRow("Pairs[0].Value")]
    [DataRow("Pairs[0]")]
    [DataRow("Creds[Password]")]
    public void AnIndexerIntoAListKeyedPasswordIsRedacted(string path)
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate(path, new CredentialSource(), "Source", "{Binding}", "OneWay",
            typeof(string), "Text", () => null));
        Assert.IsTrue(result.RootElement.TryGetProperty("redacted", out var redacted) && redacted.GetBoolean(),
            result.RootElement.GetRawText());
    }

    [TestMethod]
    public void ASingleEntryKeyedPasswordIsRedacted()
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate("", new KeyValuePair<string, string>("DbPassword", "hunter2"),
            "Source", "{Binding}", "OneWay", typeof(object), "DataContext", () => null));
        Assert.IsTrue(result.RootElement.GetProperty("redacted").GetBoolean(), result.RootElement.GetRawText());
    }

    [TestMethod]
    [DataRow("Names[0]")]
    [DataRow("Logins[0].User")]
    public void AnIndexerIntoAListWithoutAPasswordKeyIsNotRedacted(string path)
    {
        using var result = JsonDocument.Parse(BindingDiagnosis.Evaluate(path, new CredentialSource(), "Source", "{Binding}",
            "OneWay", typeof(string), "Text", () => null));
        Assert.IsFalse(result.RootElement.TryGetProperty("redacted", out _), result.RootElement.GetRawText());
    }

    [TestMethod]
    public void WriteSourceTextsAreBudgetedInUtf8Bytes()
    {
        // 6000 CJK characters are 18000 UTF-8 bytes: within a character count, over the relay's byte budget.
        string wide = new('文', 6000);
        string clipped = BindingDiagnosis.Clip(wide);
        Assert.IsTrue(System.Text.Encoding.UTF8.GetByteCount(clipped) <= 4 * 1024 + 3, clipped.Length.ToString());
        Assert.IsTrue(clipped.EndsWith("...", StringComparison.Ordinal));
        Assert.IsNull(BindingDiagnosis.SourceBeforeJson(wide), "an old value too large for the reply is left out");
        Assert.AreEqual("short", BindingDiagnosis.SourceBeforeJson("short"));
    }
}
