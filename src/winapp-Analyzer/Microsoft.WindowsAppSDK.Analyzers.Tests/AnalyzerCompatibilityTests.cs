// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Linq;
using Microsoft.WindowsAppSDK.Analyzers.CodeFixes;
using Microsoft.WindowsAppSDK.Analyzers.Rules;
using Xunit;

namespace Microsoft.WindowsAppSDK.Analyzers.Tests;

public sealed class AnalyzerCompatibilityTests
{
    [Theory]
    [InlineData("Microsoft.CodeAnalysis")]
    [InlineData("Microsoft.CodeAnalysis.CSharp")]
    public void ShippedAnalyzerReferencesOldestSupportedCompiler(string assemblyName)
    {
        // Inspect the shipped assembly's references, not the newer Roslyn loaded by the test host.
        var reference = Assert.Single(
            typeof(UwpApiAnalyzer).Assembly.GetReferencedAssemblies(),
            reference => reference.Name == assemblyName);

        Assert.Equal(new Version(4, 8, 0, 0), reference.Version);
    }

    [Theory]
    [InlineData("Microsoft.CodeAnalysis")]
    [InlineData("Microsoft.CodeAnalysis.CSharp")]
    [InlineData("Microsoft.CodeAnalysis.Workspaces")]
    public void ShippedCodeFixesReferenceOldestSupportedCompiler(string assemblyName)
    {
        var reference = Assert.Single(
            typeof(DispatcherCodeFixProvider).Assembly.GetReferencedAssemblies(),
            reference => reference.Name == assemblyName);

        Assert.Equal(new Version(4, 8, 0, 0), reference.Version);
    }

    [Fact]
    public void ShippedCodeFixesDoNotReferenceNewerRoslynAssemblies()
    {
        var roslynReferences = typeof(DispatcherCodeFixProvider).Assembly
            .GetReferencedAssemblies()
            .Where(r => r.Name is not null && r.Name.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(roslynReferences);
        Assert.All(roslynReferences, r => Assert.Equal(new Version(4, 8, 0, 0), r.Version));
    }
}
