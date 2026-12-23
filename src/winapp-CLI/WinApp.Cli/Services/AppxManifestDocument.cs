// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using System.Xml;
using System.Xml.Linq;
using WinApp.Cli.Helpers;
using WinApp.Cli.Models;

namespace WinApp.Cli.Services;

/// <summary>
/// XDocument-based wrapper for reading and manipulating AppxManifest.xml files.
/// This is a pure data class with no DI dependencies.
/// </summary>
internal class AppxManifestDocument
{
    // AppxManifest XML namespaces
    public static readonly XNamespace DefaultNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    public static readonly XNamespace UapNs = "http://schemas.microsoft.com/appx/manifest/uap/windows10";
    public static readonly XNamespace Uap3Ns = "http://schemas.microsoft.com/appx/manifest/uap/windows10/3";
    public static readonly XNamespace Uap5Ns = "http://schemas.microsoft.com/appx/manifest/uap/windows10/5";
    public static readonly XNamespace Uap8Ns = "http://schemas.microsoft.com/appx/manifest/uap/windows10/8";
    public static readonly XNamespace Uap10Ns = "http://schemas.microsoft.com/appx/manifest/uap/windows10/10";
    public static readonly XNamespace RescapNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities";
    public static readonly XNamespace BuildNs = "http://schemas.microsoft.com/developer/appx/2015/build";
    public static readonly XNamespace DesktopNs = "http://schemas.microsoft.com/appx/manifest/desktop/windows10";
    public static readonly XNamespace Desktop6Ns = "http://schemas.microsoft.com/appx/manifest/desktop/windows10/6";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly XDocument _document;

    private AppxManifestDocument(XDocument document)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
    }

    /// <summary>
    /// Direct access to the underlying XDocument for advanced operations.
    /// </summary>
    public XDocument Document => _document;

    #region Static Factory Methods

    /// <summary>
    /// Loads an AppxManifest from a file path.
    /// </summary>
    public static AppxManifestDocument Load(string path)
    {
        var doc = XDocument.Load(path);
        return new AppxManifestDocument(doc);
    }

    /// <summary>
    /// Loads an AppxManifest from a stream.
    /// </summary>
    public static AppxManifestDocument Load(Stream stream)
    {
        var doc = XDocument.Load(stream);
        return new AppxManifestDocument(doc);
    }

    /// <summary>
    /// Parses an AppxManifest from an XML string.
    /// </summary>
    public static AppxManifestDocument Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        return new AppxManifestDocument(doc);
    }

    #endregion

    #region Save / Serialize

    /// <summary>
    /// Saves the manifest to a file with UTF-8 (no BOM) encoding.
    /// </summary>
    public void Save(string path)
    {
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            Encoding = Utf8NoBom,
            OmitXmlDeclaration = _document.Declaration == null,
        };

        using var memoryStream = new MemoryStream();
        using (var writer = XmlWriter.Create(memoryStream, settings))
        {
            _document.Save(writer);
        }

        File.WriteAllBytes(path, memoryStream.ToArray());
    }

    /// <summary>
    /// Serializes the manifest to an XML string.
    /// </summary>
    public string ToXml()
    {
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            Encoding = Utf8NoBom,
            OmitXmlDeclaration = _document.Declaration == null,
        };

        using var memoryStream = new MemoryStream();
        using (var writer = XmlWriter.Create(memoryStream, settings))
        {
            _document.Save(writer);
        }

        return Utf8NoBom.GetString(memoryStream.ToArray());
    }

    #endregion

    #region Element Accessors

    /// <summary>
    /// Gets the Identity element.
    /// </summary>
    public XElement? GetIdentityElement() =>
        _document.Root?.Element(DefaultNs + "Identity");

    /// <summary>
    /// Gets the first Application element.
    /// </summary>
    public XElement? GetFirstApplicationElement() =>
        _document.Root?.Element(DefaultNs + "Applications")?.Element(DefaultNs + "Application");

    /// <summary>
    /// Gets the uap:VisualElements element from the first Application.
    /// </summary>
    public XElement? GetVisualElements() =>
        GetFirstApplicationElement()?.Element(UapNs + "VisualElements");

    /// <summary>
    /// Gets the Resources element.
    /// </summary>
    public XElement? GetResourcesElement() =>
        _document.Root?.Element(DefaultNs + "Resources");

    /// <summary>
    /// Gets the Dependencies element.
    /// </summary>
    public XElement? GetDependenciesElement() =>
        _document.Root?.Element(DefaultNs + "Dependencies");

    /// <summary>
    /// Gets the package-level Extensions element (child of Package, after Applications).
    /// </summary>
    public XElement? GetExtensionsElement() =>
        _document.Root?.Element(DefaultNs + "Extensions");

    /// <summary>
    /// Gets the Capabilities element.
    /// </summary>
    public XElement? GetCapabilitiesElement() =>
        _document.Root?.Element(DefaultNs + "Capabilities");

    /// <summary>
    /// Gets the Properties element.
    /// </summary>
    public XElement? GetPropertiesElement() =>
        _document.Root?.Element(DefaultNs + "Properties");

    /// <summary>
    /// True when the manifest declares <c>uap10:AllowExternalContent=true</c>, which marks it
    /// as a sparse identity package whose binaries/assets are resolved from an external location.
    /// </summary>
    public bool AllowsExternalContent
    {
        get
        {
            var el = GetPropertiesElement()?.Element(Uap10Ns + "AllowExternalContent");
            return el != null && string.Equals(el.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }
    }

    #endregion

    #region Identity Properties

    /// <summary>
    /// Gets or sets the Identity Name attribute.
    /// </summary>
    public string? IdentityName
    {
        get => GetIdentityElement()?.Attribute("Name")?.Value;
        set => SetIdentityAttribute("Name", value);
    }

    /// <summary>
    /// Gets or sets the Identity Publisher attribute.
    /// </summary>
    public string? IdentityPublisher
    {
        get => GetIdentityElement()?.Attribute("Publisher")?.Value;
        set => SetIdentityAttribute("Publisher", value);
    }

    /// <summary>
    /// Gets or sets the Identity Version attribute.
    /// </summary>
    public string? IdentityVersion
    {
        get => GetIdentityElement()?.Attribute("Version")?.Value;
        set => SetIdentityAttribute("Version", value);
    }

    /// <summary>
    /// Gets or sets the Identity ProcessorArchitecture attribute.
    /// </summary>
    public string? IdentityProcessorArchitecture
    {
        get => GetIdentityElement()?.Attribute("ProcessorArchitecture")?.Value;
        set => SetIdentityAttribute("ProcessorArchitecture", value);
    }

    public string? IdentityResourceId
    {
        get => GetIdentityElement()?.Attribute("ResourceId")?.Value;
        set => SetIdentityAttribute("ResourceId", value);
    }

    private void SetIdentityAttribute(string attributeName, string? value)
    {
        var identity = GetIdentityElement();
        if (identity == null)
        {
            if (value == null)
            {
                return;
            }

            identity = new XElement(DefaultNs + "Identity");
            _document.Root?.AddFirst(identity);
        }

        if (value == null)
        {
            identity.Attribute(attributeName)?.Remove();
        }
        else
        {
            identity.SetAttributeValue(attributeName, value);
        }
    }

    #endregion

    #region Development Identity

    /// <summary>
    /// Rejects manifests that a new package name can't keep separate between copies: anything but a
    /// single-application package, and any system-wide registration. Execution aliases are allowed
    /// because they are renamed; in-process WinRT classes are allowed because they are package-scoped.
    /// </summary>
    public void ValidateUniqueIdentitySupport()
    {
        var root = _document.Root;
        if (root is null || root.Name != DefaultNs + "Package")
        {
            throw UnsupportedIdentity("only a package manifest is supported, not a bundle");
        }
        if (root.Descendants(DefaultNs + "Application").Count() != 1)
        {
            throw UnsupportedIdentity("exactly one Application is supported");
        }
        foreach (var element in root.Descendants())
        {
            if (element.Name.LocalName is "MainPackageDependency" or "ExternalLocation"
                || (element.Name.LocalName is "AllowExternalContent" or "Framework" or "ResourcePackage"
                    && element.Value.Trim() is "true" or "1"))
            {
                throw UnsupportedIdentity("sparse, optional, framework, and resource packages are not supported");
            }
            if (element.Name.LocalName == "Extension"
                && element.Attribute("Category")?.Value is not ("windows.appExecutionAlias" or "windows.activatableClass.inProcessServer"))
            {
                throw UnsupportedIdentity($"extension category '{element.Attribute("Category")?.Value ?? "(missing)"}' registers something every copy would share");
            }
        }
    }

    /// <summary>
    /// Renames the package and its authored execution aliases. Call on a staged copy only, after
    /// placeholders such as <c>$targetnametoken$</c> are resolved.
    /// </summary>
    /// <returns>The identity with the original-to-renamed alias map filled in.</returns>
    public DevelopmentIdentity ApplyDevelopmentIdentity(DevelopmentIdentity identity)
    {
        IdentityName = identity.PackageName;
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var aliasAttributes = _document.Descendants()
            .Where(e => e.Name.LocalName == "ExecutionAlias")
            .Select(e => e.Attribute("Alias"))
            .OfType<XAttribute>()
            .Where(a => a.Value.Length > 0)
            .ToList();
        foreach (var alias in aliasAttributes)
        {
            var renamed = DevelopmentIdentityHelper.RenameAlias(alias.Value, identity.PackageName);
            aliases[alias.Value] = renamed;
            alias.Value = renamed;
        }
        return identity with { Aliases = aliases };
    }

    private static InvalidOperationException UnsupportedIdentity(string reason) =>
        new($"--unique-identity can't be used with this manifest: {reason}. Run without --unique-identity to test it.");

    #endregion
    #region Application Properties

    /// <summary>
    /// Gets or sets the first Application's Id attribute.
    /// </summary>
    public string? ApplicationId
    {
        get => GetFirstApplicationElement()?.Attribute("Id")?.Value;
        set => SetApplicationAttribute("Id", value);
    }

    /// <summary>
    /// Gets or sets the first Application's Executable attribute.
    /// </summary>
    public string? ApplicationExecutable
    {
        get => GetFirstApplicationElement()?.Attribute("Executable")?.Value;
        set => SetApplicationAttribute("Executable", value);
    }

    /// <summary>
    /// Gets or sets the first Application's EntryPoint attribute.
    /// </summary>
    public string? ApplicationEntryPoint
    {
        get => GetFirstApplicationElement()?.Attribute("EntryPoint")?.Value;
        set => SetApplicationAttribute("EntryPoint", value);
    }

    private void SetApplicationAttribute(string attributeName, string? value)
    {
        var app = GetFirstApplicationElement();
        if (app == null)
        {
            return;
        }

        if (value == null)
        {
            app.Attribute(attributeName)?.Remove();
        }
        else
        {
            app.SetAttributeValue(attributeName, value);
        }
    }

    #endregion

    #region VisualElements Properties

    /// <summary>
    /// Gets or sets the uap:VisualElements DisplayName attribute.
    /// </summary>
    public string? VisualElementsDisplayName
    {
        get => GetVisualElements()?.Attribute("DisplayName")?.Value;
        set
        {
            var ve = GetVisualElements();
            if (ve == null)
            {
                return;
            }

            if (value == null)
            {
                ve.Attribute("DisplayName")?.Remove();
            }
            else
            {
                ve.SetAttributeValue("DisplayName", value);
            }
        }
    }

    #endregion

    #region Resource Languages

    /// <summary>
    /// Extracts all Resource Language values.
    /// </summary>
    public List<string> GetResourceLanguages()
    {
        var resources = GetResourcesElement();
        if (resources == null)
        {
            return [];
        }

        return resources.Elements(DefaultNs + "Resource")
            .Select(r => r.Attribute("Language")?.Value)
            .Where(lang => lang != null)
            .Cast<string>()
            .ToList();
    }

    /// <summary>
    /// Replaces the Resources block with the given languages.
    /// </summary>
    public void SetResourceLanguages(IList<string> languages)
    {
        var root = _document.Root;
        if (root == null)
        {
            return;
        }

        var resources = GetResourcesElement();
        if (resources == null)
        {
            resources = new XElement(DefaultNs + "Resources");
            // Insert after Dependencies if present, otherwise after Identity
            var dependencies = GetDependenciesElement();
            if (dependencies != null)
            {
                dependencies.AddAfterSelf(resources);
            }
            else
            {
                var identity = GetIdentityElement();
                if (identity != null)
                {
                    identity.AddAfterSelf(resources);
                }
                else
                {
                    root.Add(resources);
                }
            }
        }
        else
        {
            resources.RemoveAll();
        }

        foreach (var lang in languages)
        {
            resources.Add(new XElement(DefaultNs + "Resource", new XAttribute("Language", lang)));
        }
    }

    #endregion

    #region Namespace Management

    /// <summary>
    /// Adds a prefix to the IgnorableNamespaces attribute on the Package element if not already present.
    /// </summary>
    public void AddIgnorableNamespace(string prefix)
    {
        var root = _document.Root;
        if (root == null)
        {
            return;
        }

        var ignorableAttr = root.Attribute("IgnorableNamespaces");
        if (ignorableAttr != null)
        {
            var namespaces = ignorableAttr.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (!namespaces.Contains(prefix, StringComparer.OrdinalIgnoreCase))
            {
                ignorableAttr.Value = ignorableAttr.Value + " " + prefix;
            }
        }
        else
        {
            root.SetAttributeValue("IgnorableNamespaces", prefix);
        }
    }

    /// <summary>
    /// Adds an xmlns:prefix declaration to the Package element if not already present.
    /// </summary>
    public void EnsureNamespace(string prefix, XNamespace ns)
    {
        var root = _document.Root;
        if (root == null)
        {
            return;
        }

        var existing = root.Attribute(XNamespace.Xmlns + prefix);
        if (existing == null)
        {
            root.Add(new XAttribute(XNamespace.Xmlns + prefix, ns.NamespaceName));
        }
    }

    #endregion

    #region Capabilities

    /// <summary>
    /// Adds a capability if not already present. Uses the default namespace unless a specific namespace is provided.
    /// </summary>
    public void EnsureCapability(string capabilityName, XNamespace? ns = null)
    {
        var root = _document.Root;
        if (root == null)
        {
            return;
        }

        var capabilities = GetCapabilitiesElement();
        if (capabilities == null)
        {
            capabilities = new XElement(DefaultNs + "Capabilities");
            root.Add(capabilities);
        }

        var targetNs = ns ?? DefaultNs;

        // Check all child elements for a matching Name attribute regardless of namespace
        var existing = capabilities.Elements()
            .FirstOrDefault(e => string.Equals(e.Attribute("Name")?.Value, capabilityName, StringComparison.OrdinalIgnoreCase));

        if (existing == null)
        {
            capabilities.Add(new XElement(targetNs + "Capability", new XAttribute("Name", capabilityName)));
        }
    }

    /// <summary>
    /// Declares a capability resolved by <see cref="AppxCapabilityCatalog"/>, including its XML namespace,
    /// its <c>IgnorableNamespaces</c> entry, and any <c>MaxVersionTested</c> floor it requires.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Element ORDER matters: the schema requires every <c>DeviceCapability</c> to come after all
    /// <c>Capability</c> elements, so a <c>Capability</c> is inserted ahead of the first
    /// <c>DeviceCapability</c> rather than appended. Appending regardless produces a manifest Windows
    /// rejects as soon as one device capability precedes one ordinary capability.
    /// </para>
    /// <para>
    /// Matching is by name only, across namespaces, and case-insensitively: the same capability declared
    /// twice is a schema violation regardless of which namespaces or spellings were used. This mirrors the
    /// sparse-manifest check in <c>MsixService</c>.
    /// </para>
    /// </remarks>
    public void EnsureCapability(AppxCapability capability)
    {
        var root = _document.Root;
        if (root == null)
        {
            return;
        }

        if (capability.Prefix is { Length: > 0 } prefix)
        {
            EnsureNamespace(prefix, capability.Namespace);
            AddIgnorableNamespace(prefix);
        }

        if (capability.MinimumMaxVersionTested is { Length: > 0 } floor)
        {
            EnsureMinimumMaxVersionTested(floor);
        }

        var capabilities = GetCapabilitiesElement();
        if (capabilities == null)
        {
            capabilities = new XElement(DefaultNs + "Capabilities");
            root.Add(capabilities);
        }

        var alreadyDeclared = capabilities.Elements()
            .Any(e => string.Equals(e.Attribute("Name")?.Value, capability.Name, StringComparison.OrdinalIgnoreCase));
        if (alreadyDeclared)
        {
            return;
        }

        var element = new XElement(
            capability.Namespace + capability.ElementName,
            new XAttribute("Name", capability.Name));

        var firstDeviceCapability = capabilities.Elements()
            .FirstOrDefault(e => e.Name.LocalName == "DeviceCapability");

        if (!capability.IsDeviceCapability && firstDeviceCapability != null)
        {
            firstDeviceCapability.AddBeforeSelf(element);
        }
        else
        {
            capabilities.Add(element);
        }
    }

    /// <summary>
    /// Returns the execution aliases the given application declares, or those of the first
    /// application when <paramref name="appId"/> is null.
    /// </summary>
    /// <remarks>
    /// Uses the same desktop, uap5 and uap8 leaf reader as package-wide alias extraction.
    /// Recognizing authored aliases prevents staging a generated replacement.
    /// </remarks>
    public IReadOnlyList<string> GetExecutionAliases(string? appId = null)
    {
        var app = FindApplication(appId);
        if (app == null)
        {
            return [];
        }

        return [.. ReadExecutionAliases(app).Where(alias => alias.Length > 0)];
    }

    internal IReadOnlySet<string> GetExecutionAliasesClaimedByOtherApplications(string? appId = null)
    {
        var selected = FindApplication(appId);
        return (_document.Root?.Descendants(DefaultNs + "Application") ?? [])
            .Where(app => app != selected)
            .SelectMany(ReadExecutionAliases)
            .Where(alias => alias.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    internal static IEnumerable<string> ReadExecutionAliases(XElement app) =>
        app.Descendants()
            .Where(e => e.Name.LocalName == "ExecutionAlias"
                && (e.Name.Namespace == Uap5Ns || e.Name.Namespace == DesktopNs || e.Name.Namespace == Uap8Ns))
            .Select(e => e.Attribute("Alias")?.Value)
            .Where(v => v is not null)
            .Select(v => v!);

    /// <summary>
    /// Declares <paramref name="aliasName"/> as an execution alias, unless the application already
    /// declares one. Returns the alias now in effect, or <see langword="null"/> if none could be added.
    /// </summary>
    /// <remarks>
    /// An alias the app author wrote is always left alone — they chose the command name deliberately, and
    /// replacing it would rename a command their users already type. This exists so winapp can add one to
    /// the <b>staged</b> manifest in the AppX layout, which lets a console app's output reach the terminal
    /// without editing the manifest the user has checked in.
    /// </remarks>
    public string? EnsureExecutionAlias(string aliasName, string? appId = null)
    {
        var result = AddExecutionAlias(aliasName, appId, ExecutionAliasConflictPolicy.PreserveExisting);
        return result.Status is AddExecutionAliasStatus.Added or AddExecutionAliasStatus.AlreadyExists
            ? result.AliasName : null;
    }

    internal AddExecutionAliasResult AddExecutionAlias(
        string aliasName,
        string? appId = null,
        ExecutionAliasConflictPolicy conflictPolicy = ExecutionAliasConflictPolicy.Reject)
    {
        var root = _document.Root;
        var app = FindApplication(appId);
        if (root is null)
        {
            return new(AddExecutionAliasStatus.ManifestEmpty);
        }
        if (app is null)
        {
            return new(FindApplication(null) is null
                ? AddExecutionAliasStatus.NoApplicationElement : AddExecutionAliasStatus.ApplicationIdNotFound);
        }
        if (!ExecutionAliasResolver.IsSafeAliasName(aliasName))
        {
            return new(AddExecutionAliasStatus.InvalidAliasName, aliasName);
        }

        var existing = GetExecutionAliases(appId);
        var effectiveAlias = existing.Count > 0 && conflictPolicy == ExecutionAliasConflictPolicy.PreserveExisting
            ? existing[0] : aliasName;
        if (GetExecutionAliasesClaimedByOtherApplications(appId).Contains(effectiveAlias))
        {
            return new(AddExecutionAliasStatus.ConflictingAliasExists, effectiveAlias, effectiveAlias,
                ErrorMessage: $"Execution alias '{effectiveAlias}' is already declared by another application. Choose a different alias name.");
        }
        if (existing.Count > 0 && conflictPolicy == ExecutionAliasConflictPolicy.PreserveExisting)
        {
            return new(AddExecutionAliasStatus.AlreadyExists, existing[0]);
        }

        var extensions = app.Element(DefaultNs + "Extensions");
        var aliasExtensions = extensions?.Elements()
            .Where(e => e.Name.LocalName == "Extension"
                && (e.Name.Namespace == Uap5Ns || e.Name.Namespace == Uap3Ns)
                && string.Equals(e.Attribute("Category")?.Value, "windows.appExecutionAlias", StringComparison.OrdinalIgnoreCase))
            .ToList() ?? [];
        var aliasExtension = aliasExtensions.FirstOrDefault();
        if (conflictPolicy == ExecutionAliasConflictPolicy.Coexist)
        {
            if (aliasExtensions.Count > 1 || aliasExtension is not null && (
                !TargetsApplication(aliasExtension, app, "Executable")
                || !TargetsApplication(aliasExtension, app, "EntryPoint")))
            {
                return new(AddExecutionAliasStatus.CoexistenceUnsafe, aliasName,
                    ErrorMessage: DescribeUnsafeCoexistence(aliasExtensions, app));
            }
        }

        if (existing.Contains(aliasName, StringComparer.OrdinalIgnoreCase))
        {
            return new(AddExecutionAliasStatus.AlreadyExists, aliasName);
        }
        if (existing.Count > 0 && conflictPolicy == ExecutionAliasConflictPolicy.Reject)
        {
            return new(AddExecutionAliasStatus.ConflictingAliasExists, aliasName, existing[0]);
        }

        if (aliasExtension == null)
        {
            EnsureNamespace("uap5", Uap5Ns);
            AddIgnorableNamespace("uap5");
            if (extensions is null)
            {
                extensions = new XElement(DefaultNs + "Extensions");
                app.Add(extensions);
            }
            aliasExtension = new XElement(Uap5Ns + "Extension", new XAttribute("Category", "windows.appExecutionAlias"));
            extensions.Add(aliasExtension);
        }

        var aliasNamespace = aliasExtension.Name.Namespace;
        var appExecAlias = aliasExtension.Element(aliasNamespace + "AppExecutionAlias");
        if (appExecAlias is null)
        {
            appExecAlias = new XElement(aliasNamespace + "AppExecutionAlias");
            aliasExtension.Add(appExecAlias);
        }
        var leafNamespace = aliasNamespace == Uap3Ns ? DesktopNs : aliasNamespace;
        if (leafNamespace == DesktopNs)
        {
            EnsureNamespace("desktop", DesktopNs);
            AddIgnorableNamespace("desktop");
        }
        appExecAlias.Add(new XElement(leafNamespace + "ExecutionAlias", new XAttribute("Alias", aliasName)));

        return new(AddExecutionAliasStatus.Added, aliasName);
    }

    private static bool TargetsApplication(XElement extension, XElement app, string attribute) =>
        extension.Attribute(attribute) is not { } target
        || !target.Value.Contains('$') && string.Equals(target.Value, app.Attribute(attribute)?.Value, StringComparison.OrdinalIgnoreCase);

    // DevTools launches the app through an execution alias it adds next to the app's own, and that is only safe when
    // the existing alias starts the same program. A launcher stub's alias does not.
    private static string DescribeUnsafeCoexistence(List<XElement> aliasExtensions, XElement app)
    {
        var appExecutable = app.Attribute("Executable")?.Value ?? "the app's executable";
        const string attachInstead = " Start the app another way, then run 'winapp devtools attach --pid <pid>'.";
        if (aliasExtensions.Count > 1)
        {
            return $"The app declares {aliasExtensions.Count} execution-alias extensions, so DevTools can't tell which one starts '{appExecutable}'." + attachInstead;
        }
        var extension = aliasExtensions[0];
        var aliasNames = extension.Descendants()
            .Where(e => e.Name.LocalName == "ExecutionAlias")
            .Select(e => e.Attribute("Alias")?.Value)
            .OfType<string>()
            .ToList();
        var aliases = string.Join("', '", aliasNames);
        var starts = extension.Attribute("Executable")?.Value ?? appExecutable;
        var why = string.Equals(starts, appExecutable, StringComparison.OrdinalIgnoreCase)
            ? $"starts '{starts}' with a different entry point"
            : $"starts '{starts}', not '{appExecutable}'";
        var message = $"The app's execution alias '{aliases}' {why}, so DevTools can't launch the app through it.";
        // The app's own alias still starts it with the caller's environment, which turns on source info for a late attach.
        return aliasNames.Count == 0 ? message + attachInstead :
            message + "\nTo inspect it, start it through its alias and attach:\n" +
            "    $env:ENABLE_XAML_DIAGNOSTICS_SOURCE_INFO = 1\n" +
            $"    {aliasNames[0]}\n" +
            "    winapp devtools attach --pid <pid> --source-root <project folder>";
    }

    internal ExecutionAliasResolver.AliasTarget GetExecutionAliasTarget(string layoutDirectory, string? appId = null)
    {
        var app = FindApplication(appId) ?? throw new InvalidOperationException("The requested application is not in the staged manifest.");
        var id = app.Attribute("Id")?.Value;
        var executable = app.Attribute("Executable")?.Value;
        if (string.IsNullOrWhiteSpace(IdentityName) || string.IsNullOrWhiteSpace(IdentityPublisher)
            || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(executable)
            || executable.Contains('$') || Path.IsPathRooted(executable)
            || executable.Split('\\', '/').Contains("..", StringComparer.Ordinal))
        {
            throw new InvalidOperationException("The staged manifest has no usable identity/application executable for inspection.");
        }

        var family = AppLauncherService.ComputeFamilyName(IdentityName, IdentityPublisher);
        return new(family, $"{family}!{id}", Path.GetFullPath(executable, layoutDirectory));
    }

    private XElement? FindApplication(string? appId)
    {
        var applications = _document.Root?.Descendants(DefaultNs + "Application").ToList() ?? [];
        if (applications.Count == 0)
        {
            return null;
        }

        return string.IsNullOrEmpty(appId)
            ? applications[0]
            : applications.FirstOrDefault(a => string.Equals(a.Attribute("Id")?.Value, appId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Raises every <c>TargetDeviceFamily/@MaxVersionTested</c> that is below <paramref name="minimum"/>.
    /// </summary>
    /// <remarks>
    /// Some capabilities are only honored from a given OS version — <c>systemAIModels</c> needs
    /// 10.0.26226.0 — and a manifest declaring one below its floor registers successfully while the API
    /// still fails, which is the least debuggable outcome. Only ever raises: an app that already tested
    /// against something newer keeps its value.
    /// </remarks>
    public void EnsureMinimumMaxVersionTested(string minimum)
    {
        if (!Version.TryParse(minimum, out var required))
        {
            return;
        }

        var families = _document.Root?.Element(DefaultNs + "Dependencies")
            ?.Elements(DefaultNs + "TargetDeviceFamily") ?? [];

        foreach (var attribute in families.Select(static family => family.Attribute("MaxVersionTested")))
        {
            if (attribute == null)
            {
                continue;
            }

            if (!Version.TryParse(attribute.Value, out var current) || current < required)
            {
                attribute.Value = minimum;
            }
        }
    }

    /// <summary>Raises every <c>TargetDeviceFamily/@MinVersion</c>, and the tested version with it, that is below <paramref name="minimum"/>. Returns whether any was.</summary>
    public bool EnsureMinimumWindowsVersion(string minimum)
    {
        var raised = false;
        foreach (var family in _document.Root?.Element(DefaultNs + "Dependencies")?.Elements(DefaultNs + "TargetDeviceFamily") ?? [])
        {
            if (!Version.TryParse(family.Attribute("MinVersion")?.Value, out var current) || current < Version.Parse(minimum))
            {
                family.SetAttributeValue("MinVersion", minimum);
                raised = true;
            }
        }
        EnsureMinimumMaxVersionTested(minimum);
        return raised;
    }

    #endregion

    #region Build Metadata

    /// <summary>
    /// Adds or updates a build:Item entry in the build:Metadata section.
    /// </summary>
    public void SetBuildMetadata(string toolName, string version)
    {
        var root = _document.Root;
        if (root == null)
        {
            return;
        }

        var metadata = root.Element(BuildNs + "Metadata");
        if (metadata == null)
        {
            metadata = new XElement(BuildNs + "Metadata");
            root.Add(metadata);
        }

        var existingItem = metadata.Elements(BuildNs + "Item")
            .FirstOrDefault(e => string.Equals(e.Attribute("Name")?.Value, toolName, StringComparison.OrdinalIgnoreCase));

        if (existingItem != null)
        {
            existingItem.SetAttributeValue("Version", version);
        }
        else
        {
            metadata.Add(new XElement(BuildNs + "Item",
                new XAttribute("Name", toolName),
                new XAttribute("Version", version)));
        }
    }

    #endregion

    #region Package-level Extensions

    /// <summary>
    /// Gets or creates the Package-level Extensions element (direct child of Package root).
    /// This is distinct from Application-level Extensions which live inside Application elements.
    /// </summary>
    public XElement GetOrCreatePackageLevelExtensionsElement()
    {
        var root = _document.Root ?? throw new InvalidOperationException("Document has no root element");

        // root.Element() only returns direct children, so this correctly gets
        // Package-level Extensions (not Application > Extensions)
        var extensions = root.Element(DefaultNs + "Extensions");
        if (extensions != null)
        {
            return extensions;
        }

        extensions = new XElement(DefaultNs + "Extensions");

        // Insert after Applications (standard AppxManifest element order)
        var applications = root.Element(DefaultNs + "Applications");
        if (applications != null)
        {
            applications.AddAfterSelf(extensions);
        }
        else
        {
            root.Add(extensions);
        }

        return extensions;
    }

    /// <summary>
    /// Collects all DLL paths registered in InProcessServer or ProxyStub extensions
    /// (from Package-level <c>&lt;Path&gt;</c> elements). Used for dedup when adding new entries.
    /// </summary>
    public HashSet<string> GetRegisteredExtensionDllPaths()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var root = _document.Root;
        if (root == null)
        {
            return result;
        }

        foreach (var path in root.Descendants(DefaultNs + "Path"))
        {
            var text = path.Value?.Trim();
            if (!string.IsNullOrEmpty(text))
            {
                result.Add(text);
            }
        }

        return result;
    }

    /// <summary>
    /// Adds an InProcessServer extension entry to the Package-level Extensions element.
    /// </summary>
    public void AddInProcessServerExtension(string dllPath, IEnumerable<string> activatableClasses)
    {
        var extensions = GetOrCreatePackageLevelExtensionsElement();

        var extension = new XElement(DefaultNs + "Extension",
            new XAttribute("Category", "windows.activatableClass.inProcessServer"),
            new XElement(DefaultNs + "InProcessServer",
                new XElement(DefaultNs + "Path", dllPath),
                activatableClasses.Select(cls =>
                    new XElement(DefaultNs + "ActivatableClass",
                        new XAttribute("ActivatableClassId", cls),
                        new XAttribute("ThreadingModel", "both")))));

        extensions.Add(extension);
    }

    #endregion

    #region Package Dependencies

    /// <summary>
    /// Checks if a PackageDependency with the given name prefix exists.
    /// </summary>
    public bool HasPackageDependency(string namePrefix)
    {
        var dependencies = GetDependenciesElement();
        if (dependencies == null)
        {
            return false;
        }

        return dependencies.Elements(DefaultNs + "PackageDependency")
            .Any(e => e.Attribute("Name")?.Value?.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>Adds a PackageDependency element, or raises an existing one that accepts an older version.</summary>
    public void EnsurePackageDependency(string name, string minVersion, string publisher)
    {
        var existing = GetDependenciesElement()?.Elements(DefaultNs + "PackageDependency")
            .FirstOrDefault(e => string.Equals(e.Attribute("Name")?.Value, name, StringComparison.Ordinal));
        if (!Version.TryParse(existing?.Attribute("MinVersion")?.Value, out var current) || current < Version.Parse(minVersion))
        {
            SetPackageDependency(name, minVersion, publisher);
        }
    }

    /// <summary>
    /// Adds or updates a PackageDependency element.
    /// </summary>
    public void SetPackageDependency(string name, string minVersion, string publisher)
    {
        var root = _document.Root;
        if (root == null)
        {
            return;
        }

        var dependencies = GetDependenciesElement();
        if (dependencies == null)
        {
            dependencies = new XElement(DefaultNs + "Dependencies");
            root.Add(dependencies);
        }

        var existing = dependencies.Elements(DefaultNs + "PackageDependency")
            .FirstOrDefault(e => string.Equals(e.Attribute("Name")?.Value, name, StringComparison.Ordinal));

        if (existing != null)
        {
            existing.SetAttributeValue("MinVersion", minVersion);
            existing.SetAttributeValue("Publisher", publisher);
        }
        else
        {
            dependencies.Add(new XElement(DefaultNs + "PackageDependency",
                new XAttribute("Name", name),
                new XAttribute("MinVersion", minVersion),
                new XAttribute("Publisher", publisher)));
        }
    }

    #endregion
}
