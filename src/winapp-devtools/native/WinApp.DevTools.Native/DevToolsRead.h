// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#pragma once

#include <string>
#include <vector>

struct DevToolsReadNode
{
    unsigned long long handle = 0;
    std::wstring name;          // x:Name, or empty for the (common) unnamed element
    std::wstring type;          // diagnostics type name
    // SourceInfo is carried from the census to avoid per-node UI-thread COM reads.
    std::wstring file;
    // Stable structural identity lets a later selector prove it found the same element, not a lookalike.
    std::wstring id;
    bool uniqueName = false;
    unsigned int childCount = 0;
    std::vector<DevToolsReadNode> children;
};

// One overridden property source. Report precedence, value and available file/line information.
struct DevToolsReadChainEntry
{
    std::wstring source;      // precedence label, same vocabulary as DevToolsReadProp::source
    std::wstring value;       // the value at this level (raw diagnostics spelling)
    std::wstring targetType;  // PropertyChainSource::TargetType, e.g. "Microsoft.UI.Xaml.Controls.Button"
    std::wstring file;        // PropertyChainSource::SrcInfo.FileName; empty for the type default
    unsigned int line = 0;    // Zero when the runtime supplies no handle.
    std::wstring authoredFile;     // project-relative file of the confirmed declaration of this source
    unsigned int authoredLine = 0; // its start line; zero when the build map does not confirm it
    bool winner = false;      // the effective value (exactly one per property)
};

struct DevToolsReadProp
{
    std::wstring name;
    std::wstring type;   // the value's type; serialized under the JSON key "valueType"
    std::wstring value;
    std::wstring source; // Render shape is independent of writability: color, fields, enum, number, text, bool or none.
    std::wstring editKind;

    std::vector<std::wstring> fields;

    // Empty writeType is the read-only signal; a separate flag could disagree with it.
    std::wstring writeType;

    std::vector<std::wstring> enumValues;

    // valueState distinguishes unset/binding/null from concrete text that could be written back.
    std::wstring valueState;

    std::wstring binding;

    std::wstring authored;

    std::wstring authoredKind;

    std::wstring authoredKey;

    // A DevTools write that assigned a resource and still owns the value: "themeResource"/"staticResource" and its
    // key. Kept apart from authored*, which always describe the XAML file.
    std::wstring liveResourceKind;

    std::wstring liveResourceKey;

    // Supported complex values expose one level of ordinary child rows, sharing top-level rendering.
    std::vector<DevToolsReadProp> children;

    std::vector<DevToolsReadChainEntry> chain;

    // The value is a secret (see DevToolsRead_IsSecretProperty) and was replaced by kDevToolsRedacted.
    bool redacted = false;

    // True when the runtime's winning value carries MetadataBit IsValueBindingExpression (0x10),
    // independent of provenance (source may be "DevTools" for a DevTools-installed binding).
    bool isBinding = false;

    // WinUI's Default slot can contain inherited text formatting, not the property's type default.
    bool defaultMayBeInherited = false;
};

// A secret's value never leaves the app: PasswordBox.Password, or any property whose name ends in "Password".
inline constexpr wchar_t kDevToolsRedacted[] = L"<redacted>";
bool DevToolsRead_IsSecretProperty(const std::wstring& name);
// Replaces secret attribute and property-element values in authored XAML text, keeping the names.
void DevToolsRead_RedactXaml(std::wstring& xaml);

// Replaces a secret row's value, literal authored value and precedence values, and makes it read-only.
void DevToolsRead_Redact(DevToolsReadProp& prop);

std::wstring DevToolsRead_SerializeTree(const std::vector<DevToolsReadNode>& roots);

std::wstring DevToolsRead_SerializeProps(unsigned long long handle, const std::vector<DevToolsReadProp>& props,
                                    const std::wstring& authoredState);

// The value source of a local value DevTools itself wrote during this session. The runtime reports it as Local, but
// it came from no XAML line, and whatever the XAML authored for it no longer applies.
inline constexpr wchar_t kDevToolsReadLiveEditSource[] = L"DevTools";

// WinUI reports some UIElement properties (Translation, Scale, RasterizationScale...) as Local on every element even
// when nothing set them. True when this row is one of those at the value it has when nothing set it.
bool DevToolsRead_IsUnsetRuntimeLocal(const std::wstring& name, const std::wstring& value);

// Where a row's value came from, in one label: a DevTools live edit first, then what the developer authored on this
// element (a resource, a binding), and the runtime precedence slot only when nothing was authored here. The runtime
// applies a {ThemeResource} as a plain local value, so the slot alone would say "Local" for it. The full label names
// the resource key or the authored markup (`get-property`, through the wire's `origin`); `compact` is the DevTools
// window's pill.
std::wstring DevToolsRead_OriginLabel(const std::wstring& authoredKind, const std::wstring& authored,
                                      const std::wstring& authoredKey, const std::wstring& binding,
                                      const std::wstring& valueSource, bool compact, bool defaultMayBeInherited = false,
                                      const std::wstring& liveResourceKind = {}, const std::wstring& liveResourceKey = {});

std::wstring DevToolsRead_NormalizeColor(const std::wstring& raw);
bool DevToolsRead_IsHexColor(const std::wstring& value);

// Serialize prop/value/valueType. valueType names the emitted value, never resource provenance.
std::wstring DevToolsRead_SerializeResolve(const std::wstring& prop, const std::wstring& value,
                                      const std::wstring& valueType);

// Serialize available layout groups: desired, render, actual, root offset, parent, inParent and grid.
struct DevToolsReadLayout
{
    unsigned long long handle = 0;
    bool haveDesired = false, haveRender = false, haveActual = false, haveOffset = false;
    float desiredW = 0, desiredH = 0, renderW = 0, renderH = 0;
    double actualW = 0, actualH = 0;
    float offsetX = 0, offsetY = 0;
    std::wstring parentType, parentHandle;
    bool haveParentBox = false;
    float parentW = 0, parentH = 0;
    bool haveInParent = false;
    float inParentX = 0, inParentY = 0;
    std::wstring parentOrientation, parentSpacing, parentPadding;
    int childIndex = -1, childCount = 0;
    std::wstring gridRow, gridColumn, gridRowSpan, gridColumnSpan;
    // Where the element is on screen, in physical pixels (what UI Automation reports).
    bool haveScreen = false;
    double screenX = 0, screenY = 0, screenW = 0, screenH = 0;
};

std::wstring DevToolsRead_SerializeLayout(const DevToolsReadLayout& L);

// Maps a rectangle (x, y, w, h) in a window's logical screen pixels to physical ones, given where the window's client
// area is in both. A window that is not per-monitor DPI aware is stretched to the monitor's scale, so its logical
// pixels are not the physical ones UI Automation reports. False when the client area is empty.
bool DevToolsRead_LogicalToPhysical(double logicalLeft, double logicalTop, double logicalRight, double logicalBottom,
                                    double physicalLeft, double physicalTop, double physicalRight, double physicalBottom,
                                    double& x, double& y, double& w, double& h);

// Core-property curation controls ordering and the compact overlay card, never wire read inclusion.
bool DevToolsRead_IsCoreProp(const std::wstring& name);

// Classify what the developer literally wrote into one of the `authoredKind` tokens (see DevToolsReadProp).
std::wstring DevToolsRead_ClassifyAuthored(const std::wstring& authored);

std::vector<std::wstring> DevToolsRead_FieldLabels(const std::wstring& valueType);

std::wstring DevToolsRead_DeriveWriteType(const std::wstring& declaredType, bool isEnum);

// The value types DevToolsRead_DeriveWriteType accepts as written text: each must also read back as text.
const std::vector<std::wstring>& DevToolsRead_ParsableTypes();

// Whether the SUB-PROPERTIES of a complex value may be written in place.
// Child edits mutate a referenced object, so resource-backed/shared values must be refused.
bool DevToolsRead_ChildEditingIsSafe(const std::wstring& valueSource, const std::wstring& authoredKind);

std::wstring DevToolsRead_ExpandableKind(const std::wstring& valueType);

std::wstring DevToolsRead_AuthoredKey(const std::wstring& authored);

// The DISPLAY name for a type string reported by the diagnostics property chain.
// Assembly-qualified CLR type names must be cut at the assembly comma before dropping namespaces.
std::wstring DevToolsRead_ShortTypeName(const std::wstring& type);
