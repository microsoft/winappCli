// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#include "DevToolsAuthored.h"
#include "DevToolsSourcePath.h"
#include "DevToolsCommentAnchor.h"
#include "DevToolsCommentText.h"
#include "DevToolsText.h"

#include <windows.h>
#include <winioctl.h>
#include <xmllite.h>
#include <shellapi.h>
#include <bcrypt.h>

#include <cstdio>
#include <string>
#include <fstream>
#include <iterator>
#include "DevToolsTestCheck.h"

static std::string FixtureHash(std::string bytes)
{
    unsigned char hash[32]{};
    if (BCryptHash(BCRYPT_SHA256_ALG_HANDLE, nullptr, 0, reinterpret_cast<PUCHAR>(bytes.data()),
        static_cast<ULONG>(bytes.size()), hash, sizeof(hash)) < 0) return {};
    std::string result;
    constexpr char hex[] = "0123456789ABCDEF";
    for (auto byte : hash) { result += hex[byte >> 4]; result += hex[byte & 15]; }
    return result;
}

static std::wstring MakeFixture()
{
    wchar_t cwd[MAX_PATH]{};
    GetCurrentDirectoryW(MAX_PATH, cwd);
    std::wstring root = std::wstring(cwd) + L"\\winapp-authored-" + std::to_wstring(GetCurrentProcessId());
    CreateDirectoryW(root.c_str(), nullptr);

    const char text[] =
        "<Page>\r\n"
        "  <TextBlock\r\n"
        "      x:Name=\"Title\"\r\n"
        "      Tag='a>b'\r\n"
        "      Text=\"{x:Bind Vm.Title, Mode=OneWay}\" />\r\n"
        "  <StackPanel><TextBlock Text=\"hi\"/></StackPanel>\r\n"
        "  <Border>  <!-- header -->\r\n"
        "  </Border>\r\n"
        "            <StackPanel><TextBlock x:Name=\"RepeatedLabel\" Text=\"Repeated template label\"/><Button Content=\"Template action\"/></StackPanel>\r\n"
        "            <TextBlock Text=\"{x:Bind ViewModel.ListHeading, Mode=OneWay}\" FontFamily=\"Georgia\" FontSize=\"24\" />\r\n"
        "            <TextBlock Text=\"{x:Bind ViewModel.ListSummary}\" AutomationProperties.AutomationId=\"TaskCountText\" />\r\n"
        "  <TextBlock Text=\"{x:Bind Vm.Title,\r\n"
        "      Mode=OneWay}\" />\r\n"
        "</Page>\r\n";
    const std::wstring path = root + L"\\MainWindow.xaml";
    HANDLE file = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    Check(file != INVALID_HANDLE_VALUE, "the source fixture is created");
    if (file != INVALID_HANDLE_VALUE) {
        DWORD written = 0;
        const BOOL ok = WriteFile(file, text, static_cast<DWORD>(sizeof(text) - 1), &written, nullptr);
        Check(ok && written == sizeof(text) - 1, "the complete source fixture is written");
        CloseHandle(file);
    }
    return root;
}

static void Test_ElementSpanIsReusableAndPreservesAuthoredText()
{
    const std::wstring root = MakeFixture();
    DevToolsAuthored_Init(root, 0);

    const std::wstring whole = L"<TextBlock\n  x:Name=\"Title\"\n  Tag='a>b'\n"
                               L"  Text=\"{x:Bind Vm.Title, Mode=OneWay}\" />";

    std::wstring xaml;
    const DevToolsAuthoredState state = DevToolsAuthored_ReadElement(L"ms-appx:///MainWindow.xaml", 2, &xaml);
    Check(state == DevToolsAuthoredState::Available, "the element declaration is available");
    Check(xaml == whole, "the whole authored declaration is preserved for display");

    // Every continuation line must recover the same complete authored declaration.
    for (unsigned int line = 2; line <= 5; ++line) {
        std::wstring fromInside;
        DevToolsAuthored_ReadElement(L"ms-appx:///MainWindow.xaml", line, &fromInside);
        char what[96];
        std::snprintf(what, sizeof(what), "source line %u resolves to the whole opening tag", line);
        Check(fromInside == whole, what);
    }

    // The element that opens AND closes on one line is still its own declaration, not the one above it.
    std::wstring page;
    DevToolsAuthored_ReadElement(L"ms-appx:///MainWindow.xaml", 1, &page);
    Check(page == L"<Page>", "a single-line element resolves to itself");

    // The source alone cannot distinguish the parent from its child on a compact line.
    std::wstring compact;
    DevToolsAuthored_ReadElement(L"ms-appx:///MainWindow.xaml", 6, &compact);
    Check(compact.empty(), "M4: compact markup without column/identity must not claim the parent");
    Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 9, &compact, 36,
        L"Microsoft.UI.Xaml.Controls.TextBlock", L"RepeatedLabel") == DevToolsAuthoredState::Available &&
        compact == L"<TextBlock x:Name=\"RepeatedLabel\" Text=\"Repeated template label\"/>",
        "M4: native evidence column 36 selects the child, not StackPanel");
    std::wstring authoredText;
    Check(DevToolsAuthored_FindAttribute(compact, L"Text", &authoredText) && authoredText == L"Repeated template label",
        "M4: compact child source supplies its actually authored Text value");
    Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 9, &compact, 14,
        L"Microsoft.UI.Xaml.Controls.TextBlock", L"RepeatedLabel") == DevToolsAuthoredState::Unavailable && compact.empty(),
        "M4: a parent column cannot pass a child identity check");
    Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 9, &compact, 36,
        L"Microsoft.UI.Xaml.Controls.TextBlock", L"WrongName") == DevToolsAuthoredState::Unavailable && compact.empty(),
        "M4: a mismatching name is unavailable rather than silently attributed");
    Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 2, &compact, 5,
        L"Microsoft.UI.Xaml.Controls.TextBlock", L"Title") == DevToolsAuthoredState::Available && compact == whole,
        "M4: multiline named declarations preserve identity and complete markup");
    const std::wstring heading =
        L"<TextBlock Text=\"{x:Bind ViewModel.ListHeading, Mode=OneWay}\" FontFamily=\"Georgia\" FontSize=\"24\" />";
    for (unsigned column : {0u, 13u, 14u, 12u + static_cast<unsigned>(heading.size())}) {
        Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 10, &compact, column,
            L"Microsoft.UI.Xaml.Controls.TextBlock", L"") == DevToolsAuthoredState::Available && compact == heading,
            "unnamed one-line x:Bind heading resolves at valid source coordinates");
    }
    for (unsigned column : {1u, 12u, 13u + static_cast<unsigned>(heading.size())}) {
        Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 10, &compact, column,
            L"Microsoft.UI.Xaml.Controls.TextBlock", L"") == DevToolsAuthoredState::Unavailable && compact.empty(),
            "out-of-tag coordinates remain unavailable rather than attributing a neighboring declaration");
    }
    Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 10, &compact, 14,
        L"Microsoft.UI.Xaml.Controls.TextBlock", L"TaskCountText") == DevToolsAuthoredState::Unavailable,
        "the following summary cannot donate its identity to the unnamed heading");

    // A comment is not an element declaration, and neither is a closing tag.
    std::wstring commented;
    DevToolsAuthored_ReadElement(L"ms-appx:///MainWindow.xaml", 7, &commented);
    Check(commented == L"<Border>", "a trailing comment is not mistaken for the element");
    std::wstring closing;
    DevToolsAuthored_ReadElement(L"ms-appx:///MainWindow.xaml", 8, &closing);
    Check(closing.empty(), "a closing tag is not an authored element declaration");

    std::wstring text;
    Check(DevToolsAuthored_FindAttribute(xaml, L"Text", &text), "the same declaration supplies property authorship");
    Check(text == L"{x:Bind Vm.Title, Mode=OneWay}", "property extraction still returns the authored value");
    Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 12, &xaml, 3, L"TextBlock")
        == DevToolsAuthoredState::Available &&
        xaml == L"<TextBlock Text=\"{x:Bind Vm.Title,\n      Mode=OneWay}\" />",
        "multiline attribute whitespace is preserved rather than display-reindented");

    DeleteFileW((root + L"\\MainWindow.xaml").c_str());
    RemoveDirectoryW(root.c_str());
}

static void Test_RecordedCoordinatesOutsideCurrentDeclaration()
{
    const auto root = MakeFixture();
    const auto path = root + L"\\MainPage.xaml";
    const std::string border = std::string(32, ' ') +
        "<Border Background=\"{ThemeResource SkyBrush}\" CornerRadius=\"9,9,0,0\">";
    const std::string heading = std::string(24, ' ') +
        "<TextBlock Text=\"{x:Bind ViewModel.ListHeading, Mode=OneWay}\" FontFamily=\"Georgia\" FontSize=\"24\" />";
    std::ofstream file(path, std::ios::binary | std::ios::trunc);
    file << std::string(222, '\n') << border << '\n' << std::string(22, '\n') << heading << '\n';
    file.close();
    DevToolsAuthored_Init(root, 0);
    std::wstring span;
    Check(border.size() == 101 && heading.size() == 123, "recorded source fixture retains exact ASCII columns");
    Check(DevToolsAuthored_ReadElement(L"ms-appx:///MainPage.xaml", 223, &span, 79,
        L"Microsoft.UI.Xaml.Controls.Border", L"") == DevToolsAuthoredState::Available,
        "recorded unnamed Border coordinate identifies its own declaration");
    Check(DevToolsAuthored_ReadElement(L"ms-appx:///MainPage.xaml", 246, &span, 128,
        L"Microsoft.UI.Xaml.Controls.TextBlock", L"") == DevToolsAuthoredState::Unavailable && span.empty(),
        "recorded heading column beyond current source reproduces strict unavailability");
    Check(DevToolsAuthored_ReadElement(L"ms-appx:///MainPage.xaml", 246, &span, 123,
        L"Microsoft.UI.Xaml.Controls.TextBlock", L"") == DevToolsAuthoredState::Available,
        "same unnamed x:Bind declaration is readable at an in-tag control coordinate");
    const std::string generated = std::string(24, ' ') +
        "<TextBlock x:ConnectionId='36'                                                    FontFamily=\"Georgia\" FontSize=\"24\" />";
    Check(generated.size() == 143 && generated.find("FontSize") + 1 == 128 &&
        heading.find("FontSize") + 1 == 108,
        "exact compiler rewrite shifts FontSize while preserving the source line");
    std::ofstream rewritten(path, std::ios::binary | std::ios::trunc);
    rewritten << std::string(245, '\n') << generated << '\n';
    rewritten.close();
    DevToolsAuthored_Init(root, 0);
    Check(DevToolsAuthored_ReadElement(L"ms-appx:///MainPage.xaml", 246, &span, 128,
        L"Microsoft.UI.Xaml.Controls.TextBlock", L"") == DevToolsAuthoredState::Available,
        "production reader accepts captured column in generated coordinate space");
    std::wstring binding;
    Check(!DevToolsAuthored_FindAttribute(span, L"Text", &binding),
        "using generated XAML as authored source would lose the compiled binding");
    DeleteFileW(path.c_str());
    DeleteFileW((root + L"\\MainWindow.xaml").c_str());
    RemoveDirectoryW(root.c_str());
}

static void Test_HashCoveredCoordinates()
{
    const auto root = MakeFixture();
    const std::string heading = std::string(24, ' ') +
        "<TextBlock Text=\"{x:Bind ViewModel.ListHeading, Mode=OneWay}\" FontFamily=\"Georgia\" FontSize=\"24\" />";
    const std::string original = std::string(245, '\n') + heading + "\n";
    const std::string edited = std::string(245, '\n') + heading + " \n";
    const std::string xbf = "controlled-payload-hash-contract-not-executable-XBF";
    const auto sourcePath = root + L"\\MainPage.xaml", xbfPath = root + L"\\MainPage.xbf", inventoryPath = root + L"\\inventory.json";
    auto write = [](const std::wstring& path, const std::string& bytes) {
        std::ofstream file(path, std::ios::binary | std::ios::trunc); file << bytes;
    };
    write(sourcePath, original); write(xbfPath, xbf);
    const std::string inventory = "{\"coordinates\":[{\"source\":\"MainPage.xaml\",\"resource\":\"MainPage.xaml\","
        "\"sourceHash\":\"" + FixtureHash(original) + "\",\"xbfHash\":\"" + FixtureHash(xbf) + "\",\"elements\":["
        "{\"line\":246,\"endLine\":246,\"column\":25,\"type\":\"TextBlock\"}]}]}";
    write(inventoryPath, inventory);
    const auto hash = FixtureHash(inventory);
    auto initialize = [&](const std::wstring& payload, const std::wstring& expected) {
        DevToolsAuthored_Init(root, 0);
        DevToolsAuthored_InitCoordinates(inventoryPath, expected, payload);
    };
    initialize(root, std::wstring(hash.begin(), hash.end()));
    std::wstring span, value;
    DevToolsAuthoredLocation location;
    Check(DevToolsAuthored_ReadElement(L"ms-appx:///MainPage.xaml", 246, &span, 128, L"TextBlock", L"", &location)
        == DevToolsAuthoredState::Available, "hash-covered map resolves exact recorded emitted column");
    Check(location.line == 246 && location.column == 25 && location.mapped,
        "raw source coordinates are not replaced; authored coordinates are separately identified");
    Check(location.endLine == 246, "the declaration's last start-tag line comes from the build map");
    {
        DevToolsAuthoredLocation located;
        Check(DevToolsAuthored_Locate(L"ms-appx:///MainPage.xaml", 246, 128, L"Microsoft.UI.Xaml.Controls.TextBlock", L"", &located) &&
            located.line == 246 && located.endLine == 246 && located.column == 25 && located.sourceFile == L"MainPage.xaml",
            "a confirmed declaration is located without reading its text");
        Check(!DevToolsAuthored_Locate(L"ms-appx:///MainPage.xaml", 246, 128, L"Button", L"", &located),
            "a different element type is not located");
        write(sourcePath, edited);
        Check(!DevToolsAuthored_Locate(L"ms-appx:///MainPage.xaml", 246, 128, L"TextBlock", L"", &located),
            "a declaration whose line changed since the build is not located");
        write(sourcePath, original);
        Check(DevToolsAuthored_Locate(L"ms-appx:///MainPage.xaml", 246, 128, L"TextBlock", L"", &located),
            "restoring the built source locates it again");
    }
    Check(DevToolsAuthored_FindAttribute(span, L"Text", &value) &&
        value == L"{x:Bind ViewModel.ListHeading, Mode=OneWay}", "mapped reader retains original binding expression");
    {
        // A UserControl that names its own root (x:Name on its x:Class element) reports that name at an unnamed usage.
        const std::string usage = "<local:ControlExample SampleDefinition=\"a.txt\" />";
        const std::string page = usage + "\n";
        write(root + L"\\Page2.xaml", page);
        write(root + L"\\Page2.xbf", xbf);
        const std::string selfNamed = "{\"coordinates\":[{\"source\":\"Page2.xaml\",\"resource\":\"Page2.xaml\","
            "\"sourceHash\":\"" + FixtureHash(page) + "\",\"xbfHash\":\"" + FixtureHash(xbf) + "\",\"elements\":["
            "{\"line\":1,\"endLine\":1,\"column\":1,\"type\":\"ControlExample\"}]},"
            "{\"source\":\"MainPage.xaml\",\"resource\":\"MainPage.xaml\",\"sourceHash\":\"" + FixtureHash(original) +
            "\",\"xbfHash\":\"" + FixtureHash(xbf) + "\",\"elements\":["
            "{\"line\":246,\"endLine\":246,\"column\":25,\"type\":\"UserControl\",\"name\":\"RootPanel\",\"runtimeClass\":\"App.ControlExample\"}]}]}";
        write(inventoryPath, selfNamed);
        const auto selfNamedHash = FixtureHash(selfNamed);
        initialize(root, std::wstring(selfNamedHash.begin(), selfNamedHash.end()));
        std::wstring found;
        Check(DevToolsAuthored_ReadElement(L"ms-appx:///Page2.xaml", 1, &found, 40, L"App.ControlExample", L"RootPanel")
            == DevToolsAuthoredState::Available && found == std::wstring(usage.begin(), usage.end()),
            "an unnamed usage of a self-named UserControl maps");
        Check(DevToolsAuthored_ReadElement(L"ms-appx:///Page2.xaml", 1, &found, 40, L"App.ControlExample", L"Other")
            == DevToolsAuthoredState::Unavailable, "a runtime name the type does not give itself is still refused");
        DeleteFileW((root + L"\\Page2.xaml").c_str());
        DeleteFileW((root + L"\\Page2.xbf").c_str());
        write(inventoryPath, inventory);
        initialize(root, std::wstring(hash.begin(), hash.end()));
    }
    {
        HANDLE held = CreateFileW(inventoryPath.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
            OPEN_EXISTING, FILE_FLAG_DELETE_ON_CLOSE, nullptr);
        initialize(root, std::wstring(hash.begin(), hash.end()));
        Check(held != INVALID_HANDLE_VALUE && DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock")
            == DevToolsAuthoredState::Available, "inventory the CLI holds delete-on-close is still readable");
        if (held != INVALID_HANDLE_VALUE) CloseHandle(held);
        Check(GetFileAttributesW(inventoryPath.c_str()) == INVALID_FILE_ATTRIBUTES,
            "closing the CLI's handle removes the inventory");
        write(inventoryPath, inventory);
    }
    auto partial = inventory;
    partial.insert(1, "\"coordinateExclusions\":[{\"source\":\"MainWindow.xaml\",\"resource\":\"MainWindow.xaml\","
        "\"reason\":\"Saved compiler association is unverified.\"}],");
    write(inventoryPath, partial);
    const auto partialHash = FixtureHash(partial);
    initialize(root, std::wstring(partialHash.begin(), partialHash.end()));
    for (const auto spelling : { L"MainWindow.xaml", L"/MainWindow.xaml", L"\\MainWindow.xaml", L"ms-appx:///MainWindow.xaml" }) {
        Check(DevToolsAuthored_ReadElement(spelling, 2, &span, 3, L"TextBlock", L"Title")
            == DevToolsAuthoredState::UnverifiedBuild, "excluded source cannot fall through to plausible original coordinates");
    }
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock")
        == DevToolsAuthoredState::Available, "excluded dictionary does not invalidate another proven source");
    write(inventoryPath, inventory);
    initialize(root, std::wstring(hash.begin(), hash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"Button") == DevToolsAuthoredState::Unavailable,
        "mapping does not waive selected runtime type");
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock", L"Wrong") == DevToolsAuthoredState::Unavailable,
        "mapping does not waive selected runtime name");
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 0, L"TextBlock") == DevToolsAuthoredState::Unavailable,
        "mapping never guesses a missing column");
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 144, L"TextBlock") == DevToolsAuthoredState::Available,
        "unique declaration survives uncertain generated ConnectionId width without claiming loaded bytes");
    write(sourcePath, edited);
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::Stale,
        "source edited after a successful read is rehashed rather than served from the old cache");
    write(sourcePath, original);
    initialize(L"", std::wstring(hash.begin(), hash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::UnverifiedBuild,
        "an unproved deployed payload cannot use the compiler map");
    initialize(root, std::wstring(64, L'A'));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 25, L"TextBlock") == DevToolsAuthoredState::UnverifiedBuild,
        "invalid inventory hash cannot fall back to plausible original coordinates");
    initialize(L"", std::wstring(hash.begin(), hash.end()));
    write(xbfPath, "different-deployment");
    initialize(root, std::wstring(hash.begin(), hash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::UnverifiedBuild,
        "different deployed XBF rejects the selected compiler table");
    write(xbfPath, xbf);
    write(sourcePath, edited);
    initialize(root, std::wstring(hash.begin(), hash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::Stale,
        "changed source bytes fail even when line and column remain plausible");
    DevToolsAuthored_Init(root, 0);
    write(sourcePath, original);
    const auto priPath = root + L"\\resources.pri";
    const std::string pri = "controlled-PRI-host-resource-key-verified-separately";
    write(priPath, pri);
    std::string indexed = inventory;
    indexed.insert(indexed.find("\"elements\""), "\"priHash\":\"" + FixtureHash(pri) + "\",");
    write(inventoryPath, indexed);
    auto indexedHash = FixtureHash(indexed);
    initialize(root, std::wstring(indexedHash.begin(), indexedHash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::Available,
        "verified whole-PRI identity admits the host-proven embedded resource");
    HANDLE replacement = CreateFileW(priPath.c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    Check(replacement == INVALID_HANDLE_VALUE, "native source reader retains the PRI after launcher handoff");
    if (replacement != INVALID_HANDLE_VALUE) CloseHandle(replacement);
    DevToolsAuthored_Init(root, 0);
    std::string pathIndexed = indexed;
    pathIndexed.insert(pathIndexed.find("\"elements\""), "\"payloadPaths\":[\"MainPage.xbf\"],");
    write(inventoryPath, pathIndexed);
    auto pathHash = FixtureHash(pathIndexed);
    initialize(root, std::wstring(pathHash.begin(), pathHash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::Available,
        "PRI Path admission verifies the referenced XBF as well as the index");
    replacement = CreateFileW(xbfPath.c_str(), GENERIC_WRITE, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr);
    Check(replacement == INVALID_HANDLE_VALUE, "native source reader retains referenced PRI Path bytes");
    if (replacement != INVALID_HANDLE_VALUE) CloseHandle(replacement);
    DevToolsAuthored_Init(root, 0);
    write(xbfPath, "changed-reference");
    initialize(root, std::wstring(pathHash.begin(), pathHash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::UnverifiedBuild,
        "unchanged PRI cannot conceal a changed referenced XBF");
    DevToolsAuthored_Init(root, 0);
    write(xbfPath, xbf);
    write(inventoryPath, indexed);
    DevToolsAuthored_Init(root, 0);
    write(priPath, "changed-PRI");
    initialize(root, std::wstring(indexedHash.begin(), indexedHash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::UnverifiedBuild,
        "changed PRI cannot reuse the selected resource association");
    DevToolsAuthored_Init(root, 0);
    write(priPath, pri);
    indexed.insert(1, "\"coordinatesAdvisory\":true,");
    write(inventoryPath, indexed);
    indexedHash = FixtureHash(indexed);
    initialize(root, std::wstring(indexedHash.begin(), indexedHash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::UnverifiedBuild,
        "explicit advisory inventories cannot bypass disk admission");
    Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 2, &span, 3, L"TextBlock", L"Title") == DevToolsAuthoredState::Available,
        "an advisory map does not disable unaffected original declarations");
    DevToolsAuthored_Init(root, 0);
    auto likely = inventory;
    likely.insert(likely.find("\"elements\""),
        "\"attribution\":\"likely\",\"evidence\":\"Compiler artifacts are missing; line preservation unverified.\",");
    write(inventoryPath, likely);
    const auto likelyHash = FixtureHash(likely);
    initialize(L"", std::wstring(likelyHash.begin(), likelyHash.end()));
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock", L"", &location)
        == DevToolsAuthoredState::Likely && location.mapped && !location.evidence.empty() && location.column == 25,
        "missing compiled proof yields explicit likely source with authored coordinates and missing evidence");
    Check(DevToolsAuthored_ReadElement(L"", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::NoSourceInfo,
        "likely attribution never invents a missing runtime URI");
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"Button") == DevToolsAuthoredState::Unavailable,
        "likely attribution still rejects runtime type mismatch");
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock", L"Other") == DevToolsAuthoredState::Unavailable,
        "likely attribution still rejects runtime name mismatch");
    write(sourcePath, edited);
    Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", 246, &span, 128, L"TextBlock") == DevToolsAuthoredState::Stale,
        "likely attribution rehashes current source after disk edits or hot reload");
    DevToolsAuthored_Init(root, 0);
    DeleteFileW(priPath.c_str());
    DeleteFileW(sourcePath.c_str()); DeleteFileW(xbfPath.c_str()); DeleteFileW(inventoryPath.c_str());
    DeleteFileW((root + L"\\MainWindow.xaml").c_str()); RemoveDirectoryW(root.c_str());
}

static void Test_UniqueAuthoredLineCountsEveryOpeningSpan()
{
    const auto root = MakeFixture();
    const auto sourcePath = root + L"\\MainPage.xaml", xbfPath = root + L"\\MainPage.xbf", inventoryPath = root + L"\\inventory.json";
    auto write = [](const std::wstring& path, const std::string& bytes) {
        std::ofstream file(path, std::ios::binary | std::ios::trunc); file << bytes;
    };
    const std::string xbf = "disk-identity-contract-not-loaded-XBF";
    write(xbfPath, xbf);
    auto element = [](int start, int end, int column, const std::string& type, const std::string& name) {
        return "{\"line\":" + std::to_string(start) + ",\"endLine\":" + std::to_string(end) +
            ",\"column\":" + std::to_string(column) +
            ",\"type\":\"" + type + "\",\"name\":\"" + name + "\"}";
    };
    auto check = [&](const std::string& source, const std::string& elements, unsigned int line, const wchar_t* name,
        DevToolsAuthoredState expected, const char* message) {
        DevToolsAuthored_Init(root, 0);
        write(sourcePath, source);
        const std::string inventory = "{\"coordinates\":[{\"source\":\"MainPage.xaml\",\"resource\":\"MainPage.xaml\","
            "\"sourceHash\":\"" + FixtureHash(source) + "\",\"xbfHash\":\"" + FixtureHash(xbf) + "\",\"elements\":[" + elements + "]}]}";
        write(inventoryPath, inventory);
        const auto hash = FixtureHash(inventory);
        DevToolsAuthored_InitCoordinates(inventoryPath, std::wstring(hash.begin(), hash.end()), root);
        std::wstring span;
        Check(DevToolsAuthored_ReadElement(L"MainPage.xaml", line, &span, 128, L"TextBlock", name) == expected, message);
    };
    check("<Grid><TextBlock x:Name='Heading'/></Grid>",
        element(1, 1, 1, "Grid", "") + "," + element(1, 1, 7, "TextBlock", "Heading"), 1, L"Heading",
        DevToolsAuthoredState::Unavailable, "different type parent on the same line still makes the declaration ambiguous");
    check("<Border\n/><TextBlock x:Name='Heading'/>",
        element(1, 2, 1, "Border", "") + "," + element(2, 2, 3, "TextBlock", "Heading"), 2, L"Heading",
        DevToolsAuthoredState::Unavailable, "continuation span counts before filtering to the matching named element");
    check("<TextBlock x:Name='Heading'/><TextBlock/>",
        element(1, 1, 1, "TextBlock", "Heading") + "," + element(1, 1, 28, "TextBlock", ""), 1, L"Heading",
        DevToolsAuthoredState::Unavailable, "runtime name cannot select one of multiple declarations on the line");
    check("<TextBlock\n Text='binding'\n/>", element(1, 3, 1, "TextBlock", ""), 2, L"",
        DevToolsAuthoredState::Available, "unique multiline opening span maps its continuation to the authored start");
    check("<TextBlock x:Name='Heading'/>", element(1, 1, 1, "TextBlock", "Heading"), 1, L"",
        DevToolsAuthoredState::Unavailable, "missing runtime name does not waive an authored name mismatch");
    check("<DataTemplate>\n<TextBlock/>\n</DataTemplate>",
        element(1, 1, 1, "DataTemplate", "") + "," + element(2, 2, 1, "TextBlock", ""), 2, L"",
        DevToolsAuthoredState::Available, "one template declaration is not multiple declarations because instances repeat");
    DevToolsAuthored_Init(root, 0);
    DeleteFileW(sourcePath.c_str()); DeleteFileW(xbfPath.c_str()); DeleteFileW(inventoryPath.c_str());
    DeleteFileW((root + L"\\MainWindow.xaml").c_str()); RemoveDirectoryW(root.c_str());
}

static void Test_ClassDeclarationIdentity()
{
    const auto root = MakeFixture();
    const auto path = root + L"\\Class.xaml";
    const auto read = [&](const char* markup, const wchar_t* type, const wchar_t* name, std::wstring* out) {
        std::ofstream file(path, std::ios::binary | std::ios::trunc);
        file << markup;
        file.close();
        DevToolsAuthored_Init(root, 0);
        return DevToolsAuthored_ReadElement(L"Class.xaml", 1, out, 2, type, name);
    };
    std::wstring span, value;
    Check(read("<Page xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' "
        "x:Class='App.HomePage' x:Name='Home' Tag='{x:Bind Vm.Title}'/>",
        L"App.HomePage", L"Home", &span) == DevToolsAuthoredState::Available,
        "class identity: runtime HomePage resolves its authored Page root");
    Check(DevToolsAuthored_FindAttribute(span, L"Tag", &value) && value == L"{x:Bind Vm.Title}",
        "class identity: Page root compiled binding remains available");
    Check(read("<Page xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'\n"
        "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'\n"
        "x:Class='App.HomePage' Tag='{x:Bind Vm.Title}'>\n<Grid/></Page>",
        L"App.HomePage", L"", &span) == DevToolsAuthoredState::Available &&
        DevToolsAuthored_FindAttribute(span, L"Tag", &value) && value == L"{x:Bind Vm.Title}",
        "class identity: a normal multiline non-self-closing Page root retains its compiled property");
    Check(read("<UserControl xmlns:lang='http://schemas.microsoft.com/winfx/2006/xaml' "
        "lang:Class='App.ReviewCard' Tag='{x:Bind Card.Title}'/>",
        L"App.ReviewCard", L"", &span) == DevToolsAuthoredState::Available,
        "class identity: namespace alias resolves a UserControl declaration");
    Check(DevToolsAuthored_FindAttribute(span, L"Tag", &value) && value == L"{x:Bind Card.Title}",
        "class identity: UserControl root property authorship is retained");
    Check(read("<Page xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' "
        "x:Class='Other.HomePage'/>", L"App.HomePage", L"", &span) == DevToolsAuthoredState::Unavailable && span.empty(),
        "class identity: another namespace with the same short class name is refused");
    Check(read("<Page xmlns:x='urn:not-xaml' x:Class='App.HomePage'/>",
        L"App.HomePage", L"", &span) == DevToolsAuthoredState::Unavailable,
        "class identity: a lookalike Class attribute outside the XAML namespace is refused");
    Check(read("<Page Tag=\"x:Class='App.HomePage'\"/>",
        L"App.HomePage", L"", &span) == DevToolsAuthoredState::Unavailable,
        "class identity: quoted prose cannot spoof an authored class");
    Check(read("<Page xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' "
        "x:Class='App.HomePage' x:Name='Other'/>",
        L"App.HomePage", L"Home", &span) == DevToolsAuthoredState::Unavailable,
        "class identity: a matching class does not bypass selected element name validation");
    Check(read("<Grid/>", L"Microsoft.UI.Xaml.Controls.Page", L"", &span) == DevToolsAuthoredState::Unavailable,
        "class identity: wrong ordinary tag still refuses attribution");
    DeleteFileW(path.c_str());
    DeleteFileW((root + L"\\MainWindow.xaml").c_str());
    RemoveDirectoryW(root.c_str());
}

static bool MakeJunction(const std::wstring& link, const std::wstring& target)
{
    if (!CreateDirectoryW(link.c_str(), nullptr)) return false;
    HANDLE handle = CreateFileW(link.c_str(), GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
        FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, nullptr);
    if (handle == INVALID_HANDLE_VALUE) { RemoveDirectoryW(link.c_str()); return false; }
    struct MountPoint {
        DWORD tag;
        WORD dataLength, reserved, substituteOffset, substituteLength, printOffset, printLength;
        wchar_t paths[2048];
    } data{};
    const auto substitute = L"\\??\\" + target;
    data.tag = IO_REPARSE_TAG_MOUNT_POINT;
    data.substituteLength = static_cast<WORD>(substitute.size() * sizeof(wchar_t));
    data.printOffset = data.substituteLength + sizeof(wchar_t);
    data.printLength = static_cast<WORD>(target.size() * sizeof(wchar_t));
    data.dataLength = static_cast<WORD>(8 + data.printOffset + data.printLength + sizeof(wchar_t));
    wcscpy_s(data.paths, substitute.c_str());
    wcscpy_s(data.paths + data.printOffset / sizeof(wchar_t),
        _countof(data.paths) - data.printOffset / sizeof(wchar_t), target.c_str());
    DWORD returned = 0;
    const bool ok = DeviceIoControl(handle, FSCTL_SET_REPARSE_POINT, &data,
        data.dataLength + 8, nullptr, 0, &returned, nullptr) != FALSE;
    CloseHandle(handle);
    if (!ok) RemoveDirectoryW(link.c_str());
    return ok;
}

static void Test_CanonicalContainmentAndSpellings()
{
    const auto root = MakeFixture();
    const auto source = root + L"\\source";
    const auto outside = root + L"\\outside";
    Check(CreateDirectoryW(source.c_str(), nullptr) != FALSE, "owned source directory is created");
    Check(CreateDirectoryW(outside.c_str(), nullptr) != FALSE, "owned outside directory is created");
    Check(MoveFileW((root + L"\\MainWindow.xaml").c_str(), (source + L"\\MainWindow.xaml").c_str()) != FALSE,
        "source file is inside the selected source root");
    Check(CopyFileW((source + L"\\MainWindow.xaml").c_str(), (outside + L"\\Outside.xaml").c_str(), TRUE) != FALSE,
        "outside source fixture exists independently");
    const auto alias = source + L"\\alias";
    const auto escape = source + L"\\escape";
    Check(MakeJunction(alias, source), "contained junction is created without elevation");
    Check(MakeJunction(escape, outside), "escape junction targets only our owned outside fixture");
    DevToolsAuthored_Init(source, 0);
    std::wstring resolved, text;
    Check(DevToolsSourcePath_ResolveExisting(source, L"ms-appx:///alias/MainWindow.xaml", &resolved),
        "canonical resolver permits a contained junction");
    for (const auto spelling : { L"ms-appx:///MainWindow.xaml", L"MainWindow.xaml", L"/MainWindow.xaml",
            L"\\MainWindow.xaml", L"alias\\MainWindow.xaml", L"ms-appx:///alias/MainWindow.xaml" }) {
        Check(DevToolsAuthored_ReadElement(spelling, 1, &text) == DevToolsAuthoredState::Available && text == L"<Page>",
            "legitimate source spelling preserves the authored declaration");
    }
    const auto inventoryPath = source + L"\\excluded.json";
    const std::string excluded = "{\"coordinates\":[],\"coordinateExclusions\":[{\"source\":\"MainWindow.xaml\","
        "\"resource\":\"MainWindow.xaml\",\"reason\":\"Compiler association unavailable\"}]}";
    { std::ofstream output(inventoryPath, std::ios::binary); output << excluded; }
    const auto excludedHash = FixtureHash(excluded);
    DevToolsAuthored_InitCoordinates(inventoryPath, std::wstring(excludedHash.begin(), excludedHash.end()), source);
    for (const auto spelling : { L"alias\\MainWindow.xaml", L"ms-appx:///alias/MainWindow.xaml" }) {
        Check(DevToolsAuthored_ReadElement(spelling, 1, &text) == DevToolsAuthoredState::UnverifiedBuild,
            "a contained filesystem alias cannot bypass the source exclusion");
    }
    DevToolsAuthored_Init(source, 0);
    DeleteFileW(inventoryPath.c_str());
    Check(!DevToolsSourcePath_ResolveExisting(source, L"ms-appx:///escape/Outside.xaml", &resolved),
        "canonical resolver refuses the outside junction target");
    for (const auto spelling : { L"ms-appx:///escape/Outside.xaml", L"escape\\Outside.xaml" }) {
        Check(DevToolsAuthored_ReadElement(spelling, 1, &text) == DevToolsAuthoredState::NoFile && text.empty(),
            "authored reads share canonical junction containment");
    }
    for (const auto spelling : { L"../outside/Outside.xaml", L"ms-appx:///../outside/Outside.xaml", L"missing.xaml" }) {
        Check(DevToolsAuthored_ReadElement(spelling, 1, &text) == DevToolsAuthoredState::NoFile && text.empty(),
            "invalid or unavailable source still returns noFile and clears output");
    }
    DevToolsAuthored_Init(source, 1);
    Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 1, &text) == DevToolsAuthoredState::Stale && text.empty(),
        "canonical reading preserves source staleness");
    Check(DevToolsAuthored_ReadElement(L"", 1, &text) == DevToolsAuthoredState::NoSourceInfo && text.empty(),
        "missing source metadata preserves its distinct state");
    DevToolsAuthored_Init(L"", 0);
    Check(DevToolsAuthored_ReadElement(L"MainWindow.xaml", 1, &text) == DevToolsAuthoredState::NoFile,
        "missing source root remains unavailable");
    Check(RemoveDirectoryW(alias.c_str()) != FALSE, "contained junction is removed without traversing it");
    Check(RemoveDirectoryW(escape.c_str()) != FALSE, "escape junction is removed without traversing it");
    DeleteFileW((source + L"\\MainWindow.xaml").c_str());
    DeleteFileW((outside + L"\\Outside.xaml").c_str());
    RemoveDirectoryW(source.c_str());
    RemoveDirectoryW(outside.c_str());
    RemoveDirectoryW(root.c_str());
}

static void Test_SourceQualifiedAnchors()
{
    using Handle = unsigned long long;
    std::map<Handle, std::wstring> names, types, sources;
    std::map<Handle, Handle> parents;
    std::map<Handle, std::vector<Handle>> children;
    const auto add = [&](Handle h, Handle parent, const wchar_t* name, const wchar_t* type, const wchar_t* source) {
        names[h] = name; types[h] = type; sources[h] = source;
        if (parent) { parents[h] = parent; children[parent].push_back(h); }
    };
    const auto capture = [&](Handle h) {
        return DevToolsCommentAnchor::Capture(h, names, types, sources, parents, children);
    };
    const auto resolve = [&](const std::wstring& anchor) {
        return DevToolsCommentAnchor::Resolve(anchor, names, types, sources, parents, children);
    };
    const auto clear = [&] { names.clear(); types.clear(); sources.clear(); parents.clear(); children.clear(); };
    const auto home = [&](Handle base) {
        add(base, 0, L"", L"HomePage", L"ms-appx:///HomePage.xaml");
        add(base + 1, base, L"ActionButton", L"Button", L"ms-appx:///HomePage.xaml");
        add(base + 2, base, L"CardOne", L"ReviewCard", L"ms-appx:///HomePage.xaml");
        add(base + 3, base, L"CardTwo", L"ReviewCard", L"ms-appx:///HomePage.xaml");
        add(base + 4, base + 2, L"CardAction", L"Button", L"ms-appx:///ReviewCard.xaml");
        add(base + 5, base + 3, L"CardAction", L"Button", L"ms-appx:///ReviewCard.xaml");
        add(base + 6, base, L"", L"TextBlock", L"ms-appx:///HomePage.xaml");
    };
    home(100);
    const auto action = capture(101), cardOne = capture(104), cardTwo = capture(105);
    const auto heading = capture(106);
    Check(!heading.empty() && resolve(heading) == 106,
        "unnamed heading pin uses source and structural context, not dynamic text or historical columns");
    Check(!action.empty() && !cardOne.empty() && cardOne != cardTwo,
        "H1: repeated UserControl names retain distinct authored parent anchors");
    Check(DevToolsCommentAnchor::IsUnique(Handle{104}, cardOne, names, types, sources, parents, children),
        "a named authored ancestor distinguishes a captured source scope");
    add(200, 0, L"", L"ReviewDialog", L"ms-appx:///ReviewDialog.xaml");
    add(201, 200, L"DialogEditor", L"TextBox", L"ms-appx:///ReviewDialog.xaml");
    add(202, 200, L"ActionButton", L"Button", L"ms-appx:///ReviewDialog.xaml");
    const auto dialog = capture(201);
    Check(resolve(action) == 101 && resolve(dialog) == 201,
        "H1: opening a same-name dialog never steals the HomePage note");
    for (Handle cycle = 1; cycle <= 3; ++cycle) {
        clear();
        const Handle base = cycle * 1000;
        add(base, 0, L"", L"DetailsPage", L"ms-appx:///DetailsPage.xaml");
        add(base + 1, base, L"ActionButton", L"Button", L"ms-appx:///DetailsPage.xaml");
        Check(resolve(action) == 0 && resolve(cardOne) == 0 && resolve(cardTwo) == 0,
            "H1: fresh DetailsPage leaves HomePage and ReviewCard notes unplaced");
        clear(); home(base);
        Check(resolve(heading) == base + 6,
            "unnamed heading pin survives new handles when source, ancestry and sibling slot are unchanged");
        Check(resolve(action) == base + 1 && resolve(cardOne) == base + 4 && resolve(cardTwo) == base + 5,
            "H1: fresh HomePage restores both distinct card anchors and its own note");
        add(base + 100, 0, L"", L"ReviewDialog", L"ms-appx:///ReviewDialog.xaml");
        add(base + 101, base + 100, L"DialogEditor", L"TextBox", L"ms-appx:///ReviewDialog.xaml");
        add(base + 102, base + 100, L"ActionButton", L"Button", L"ms-appx:///ReviewDialog.xaml");
        Check(resolve(dialog) == base + 101 && resolve(action) == base + 1,
            "H1: reopened dialog restores its own note without stealing a same-name HomePage note");
    }
    clear();
    home(5000); home(6000);
    Check(capture(5001) == capture(6001),
        "H1: identical source trees in two windows do not invent persistent window identity");
    Check(!DevToolsCommentAnchor::IsUnique(Handle{5001}, action, names, types, sources, parents, children),
        "repeated source scopes cannot auto-confirm one captured instance");
    sources.erase(6001);
    const wchar_t* reason = nullptr;
    Check(!DevToolsCommentAnchor::IsUnique(Handle{5001}, action, names, types, sources, parents, children, &reason) &&
        std::wstring(reason) == L"unclassified-peer",
        "a potential repeated instance with unclassified source prevents uniqueness");
    sources[6001] = L"ms-appx:///HomePage.xaml";
    sources.erase(6000);
    Check(!DevToolsCommentAnchor::IsUnique(Handle{5001}, action, names, types, sources, parents, children, &reason) &&
        std::wstring(reason) == L"unclassified-ancestor",
        "a potential repeated instance with unclassified ancestry prevents uniqueness");
    sources[6000] = L"ms-appx:///HomePage.xaml";
    sources[6001] = L"";
    Check(DevToolsCommentAnchor::IsUnique(Handle{5001}, action, names, types, sources, parents, children),
        "classified no-source controls do not invent competing authored instances");
    sources[6001] = L"ms-appx:///HomePage.xaml";
    Check(resolve(action) == 5001,
        "H1: the source-wide anchor may resolve on either identical-source window");
    const auto before = capture(5004);
    names[5002] = L"DifferentCard";
    Check(capture(5004) != before, "H1: a changed authored parent cannot satisfy the captured namescope");
    sources[5001].clear();
    Check(capture(5001).empty(), "H1: missing captured source is unavailable rather than name-only");
    Check(resolve(L"ActionButton") == 0, "H1: an unqualified name never guesses a live placement");
}

static std::wstring ReadXmlAttribute(const std::wstring& attribute)
{
    const std::wstring xml = L"\xFEFF<note Text=\"" + attribute + L"\"/>";
    IStream* stream = nullptr;
    IXmlReader* reader = nullptr;
    std::wstring value;
    if (SUCCEEDED(CreateStreamOnHGlobal(nullptr, TRUE, &stream))) {
        ULONG written = 0;
        const ULONG bytes = static_cast<ULONG>(xml.size() * sizeof(wchar_t));
        const HRESULT write = stream->Write(xml.data(), bytes, &written);
        LARGE_INTEGER zero{};
        stream->Seek(zero, STREAM_SEEK_SET, nullptr);
        if (SUCCEEDED(write) && written == bytes &&
            SUCCEEDED(CreateXmlReader(__uuidof(IXmlReader), reinterpret_cast<void**>(&reader), nullptr)) &&
            SUCCEEDED(reader->SetInput(stream))) {
            XmlNodeType node{};
            while (reader->Read(&node) == S_OK) {
                if (node != XmlNodeType_Element) continue;
                if (reader->MoveToAttributeByName(L"Text", nullptr) == S_OK) {
                    const wchar_t* text = nullptr; UINT length = 0;
                    if (SUCCEEDED(reader->GetValue(&text, &length))) value.assign(text, length);
                }
                break;
            }
        }
    }
    if (reader) reader->Release();
    if (stream) stream->Release();
    return value;
}

static void Test_ExactCommentTextAndHistoricalLabels()
{
    for (const auto& text : {
        std::wstring(L"Repeat no edit FIRST\nSECOND \u6771\u4eac"),
        std::wstring(L"Upsert preserves exact\r\nsecond line \u03a9 \u6771\u4eac"),
        std::wstring(L"  \"caf\u00e9\" & <tag>\t\r\nline two \U0001f642\\  "),
        std::wstring(L"Single CR\rline") }) {
        const auto attribute = DevToolsXmlEscape(text, true);
        Check(ReadXmlAttribute(attribute) == text,
            "M3: real XML attribute parsing preserves exact Unicode, LF, CRLF, tabs and outer whitespace");
            std::wstring oldAttribute = attribute;
            for (const auto& entity : { std::make_pair(L"&#xA;", L'\n'), std::make_pair(L"&#xD;", L'\r'),
                                       std::make_pair(L"&#x9;", L'\t') }) {
                size_t pos = 0;
                while ((pos = oldAttribute.find(entity.first, pos)) != std::wstring::npos) {
                    oldAttribute.replace(pos, wcslen(entity.first), 1, entity.second);
                    ++pos;
                }
            }
            Check(ReadXmlAttribute(oldAttribute) != text,
                "M3 negative control: the former literal XML whitespace prefill loses exact text");
        int argc = 0;
        const std::wstring command = L"winapp -t " + DevToolsCommentText::QuoteArgument(text);
        wchar_t** argv = CommandLineToArgvW(command.c_str(), &argc);
        Check(argv && argc == 3 && argv[2] == text,
            "M3: CreateProcess argument quoting round-trips exact comment prose without flattening");
        if (argv) LocalFree(argv);
        Check(DevToolsCommentText::Unchanged(text, text) &&
            DevToolsCommentText::Unchanged(DevToolsCommentText::NormalizeLineEndings(text), text),
            "M3: no-edit prefill/blur (including TextBox line normalization) skips persistence and updatedAt");
        Check(!DevToolsCommentText::Unchanged(text + L" edit", text),
            "M3: an actual text edit still requires persistence");
    }
    Check(DevToolsXmlEscape(L"{Binding is just prose}", true) == L"{}{Binding is just prose}",
        "M3: a leading brace is XAML literal text, not a markup extension");
    Check(!DevToolsCommentText::Unchanged(L"  note", L"note"),
        "M3: intentional leading/trailing whitespace is not discarded by the no-op check");
    Check(DevToolsCommentText::IsBlank(L" \r\n\t") && !DevToolsCommentText::IsBlank(L" \u6771 "),
        "M3: clear/blank detection is independent from exact saved text");
    Check(DevToolsCommentText::SourceLabel(L"HomePage.xaml", 7) == L"Historical: HomePage.xaml:7",
        "M6: stored line 7 is explicitly historical when the rebuilt live element moves to line 12");
    Check(DevToolsCommentText::SourceLabel(L"Pages\\HomePage.xaml", 7, L"ms-appx:///Pages/HomePage.xaml", 7) ==
            L"Pages\\HomePage.xaml:7",
        "a comment whose element is on screen shows its current declaration, not a historical label");
    Check(DevToolsCommentText::SourceLabel(L"HomePage.xaml", 7, L"ms-appx:///HomePage.xaml", 12) == L"HomePage.xaml:12",
        "an on-screen element that moved shows where it is now");
    Check(DevToolsCommentText::SourceLabel(L"", 7).empty(),
        "M6: no captured file does not manufacture source coordinates");
    Check(DevToolsCommentText::SavedStatus(false, true) == L"Saved." &&
        DevToolsCommentText::SavedStatus(true, true) == L"Saved on the host.",
        "a comment on authored source reports a plain save");
    Check(DevToolsCommentText::SavedStatus(false, false) == L"Saved. Not linked to source." &&
        DevToolsCommentText::SavedStatus(true, false) == L"Saved on the host. Not linked to source.",
        "a comment on an element without source says it is not linked to source");
    Check(std::wstring(DevToolsCommentText::AbsentLabel(true)) == L"not on this screen" &&
        std::wstring(DevToolsCommentText::AbsentLabel(false)) == L"not linked to source",
        "an unanchored comment is not described as off screen");
    Check(DevToolsCommentText::OffscreenNote(0).empty() &&
        DevToolsCommentText::OffscreenNote(1) == L"1 of these isn\u2019t on this screen right now, so it has no marker in the app." &&
        DevToolsCommentText::OffscreenNote(2) == L"2 of these aren\u2019t on this screen right now, so they have no marker in the app.",
        "the off-screen footnote agrees in number");
}

// An app attached with the repository as its source root reports ms-appx:///TermControl.xaml for a file deep in the
// repository. The CLI's comment resolver finds it by its path under the root, so the engine must too, or the comment
// panel says "Not linked to source" for a comment `comments list` places.
static void Test_SourceUnderTheRootIsFoundByItsPath()
{
    const auto root = MakeFixture();
    const auto write = [](const std::wstring& path) {
        std::ofstream output(path, std::ios::binary); output << "<UserControl>\r\n  <Grid/>\r\n</UserControl>\r\n";
    };
    for (const auto dir : { L"\\src", L"\\src\\Control", L"\\src\\Control\\obj", L"\\src\\Other", L"\\src\\Other\\Generated Files" })
        CreateDirectoryW((root + dir).c_str(), nullptr);
    write(root + L"\\src\\Control\\TermControl.xaml");
    write(root + L"\\src\\Control\\obj\\TermControl.xaml");
    write(root + L"\\src\\Other\\Generated Files\\TermControl.xaml");
    write(root + L"\\src\\Control\\Shared.xaml");
    write(root + L"\\src\\Other\\Shared.xaml");
    DevToolsAuthored_Init(root, 0);

    std::wstring text;
    Check(DevToolsAuthored_IsProjectSource(L"ms-appx:///TermControl.xaml"),
        "a file deep under the source root is found by its name, skipping build output and generated copies");
    Check(DevToolsAuthored_ReadElement(L"ms-appx:///TermControl.xaml", 1, &text) == DevToolsAuthoredState::Available &&
        text == L"<UserControl>", "its declarations are read from that file");
    Check(DevToolsAuthored_IsProjectSource(L"ms-appx:///Control/TermControl.xaml"),
        "a partial path matches the end of the file's path under the root");
    Check(!DevToolsAuthored_IsProjectSource(L"ms-appx:///Shared.xaml"), "a name two project files share is not guessed");
    Check(!DevToolsAuthored_IsProjectSource(L"ms-appx:///Missing.xaml"), "a file that isn't under the root is not linked");
    Check(DevToolsAuthored_IsProjectSource(L"ms-appx:///MainWindow.xaml"), "a file at the root still resolves directly");

    // Without a build map the runtime line is the compiled XAML's (here the start tag's last line), so the panel shows
    // the file without a line, as inspect and get-source do.
    { std::ofstream output(root + L"\\src\\Control\\Button.xaml", std::ios::binary);
      output << "<UserControl>\r\n  <Button\r\n      x:Name=\"Go\"\r\n      Content=\"Go\" />\r\n</UserControl>\r\n"; }
    DevToolsAuthored_Init(root, 0);
    DevToolsAuthoredLocation location;
    const auto state = DevToolsAuthored_ReadElement(L"ms-appx:///Button.xaml", 4, &text, 0, L"Button", L"Go", &location);
    Check(state == DevToolsAuthoredState::Available && !location.mapped && DevToolsAuthored_DisplayLine(state, location) == 0,
        "an unconfirmed runtime line is not shown");
    location.mapped = true; location.line = 2;
    Check(DevToolsAuthored_DisplayLine(DevToolsAuthoredState::Available, location) == 2, "a line the build map confirms is shown");
    DeleteFileW((root + L"\\src\\Control\\Button.xaml").c_str());

    DevToolsAuthored_Init(L"", 0);
    for (const auto file : { L"\\src\\Control\\TermControl.xaml", L"\\src\\Control\\obj\\TermControl.xaml",
            L"\\src\\Other\\Generated Files\\TermControl.xaml", L"\\src\\Control\\Shared.xaml", L"\\src\\Other\\Shared.xaml",
            L"\\MainWindow.xaml" })
        DeleteFileW((root + file).c_str());
    for (const auto dir : { L"\\src\\Other\\Generated Files", L"\\src\\Other", L"\\src\\Control\\obj", L"\\src\\Control", L"\\src", L"" })
        RemoveDirectoryW((root + dir).c_str());
}

// A C# call site is read from disk and redacted the way get-source redacts it: a literal on a line that names a
// password is hidden, other literals are kept.
static void Test_CSharpCallSiteIsRedacted()
{
    const auto root = MakeFixture();
    const auto project = root + L"\\csharp";
    CreateDirectoryW(project.c_str(), nullptr);
    const auto login = project + L"\\Login.cs";
    { std::ofstream output(login, std::ios::binary);
      output << "class Login\r\n{\r\n    void Render()\r\n    {\r\n        var name = TextBox(\"alice\");\r\n"
                "        var pwd = PasswordBox(\"hunter2\");\r\n    }\r\n}\r\n"; }
    std::wstring code;

    DevToolsAuthored_Init(root, 0);
    Check(DevToolsAuthored_ReadCSharp(login, 5, 0, &code), "a call site is read");
    CheckEqW(code, L"var name = TextBox(\"alice\");", "a literal on a line without a password is kept");
    Check(DevToolsAuthored_ReadCSharp(login, 6, 0, &code), "a password call site is read");
    CheckEqW(code, L"var pwd = PasswordBox(\"<redacted>\");", "a literal on a password line is redacted");

    DevToolsAuthored_Init(L"", 0);
    DeleteFileW(login.c_str());
    RemoveDirectoryW(project.c_str());
    DeleteFileW((root + L"\\MainWindow.xaml").c_str());
    RemoveDirectoryW(root.c_str());
}

// Saving a XAML file without rebuilding must not hide the elements the edit left alone, and must never report a line
// that could belong to a different element.
static void Test_EditedSourceKeepsUntouchedDeclarations()
{
    const auto root = MakeFixture();
    const auto sourcePath = root + L"\\MainPage.xaml", inventoryPath = root + L"\\inventory.json";
    auto write = [](const std::wstring& path, const std::string& bytes) {
        std::ofstream file(path, std::ios::binary | std::ios::trunc); file << bytes;
    };
    const std::string xbf = "disk-identity-contract-not-loaded-XBF";
    write(root + L"\\MainPage.xbf", xbf);
    using Lines = std::vector<std::string>;
    auto join = [](const Lines& lines) {
        std::string text;
        for (const auto& line : lines) text += line + "\n";
        return text;
    };
    // Builds `source`, with a one-line TextBlock at each of `declared`, then attaches to it.
    auto build = [&](const Lines& source, const std::vector<int>& declared, const std::string& extra = "", const std::string& parent = "") {
        DevToolsAuthored_Init(root, 0);
        write(sourcePath, join(source));
        std::string elements;
        for (int line : declared) {
            elements += (elements.empty() ? "" : ",") + ("{\"line\":" + std::to_string(line)) + ",\"endLine\":" + std::to_string(line) +
                ",\"column\":1,\"type\":\"TextBlock\"" + parent + "}";
        }
        const std::string inventory = "{\"coordinates\":[{\"source\":\"MainPage.xaml\",\"resource\":\"MainPage.xaml\","
            "\"sourceHash\":\"" + FixtureHash(join(source)) + "\",\"xbfHash\":\"" + FixtureHash(xbf) + "\"," + extra +
            "\"elements\":[" + elements + "]}]}";
        write(inventoryPath, inventory);
        const auto hash = FixtureHash(inventory);
        DevToolsAuthored_InitCoordinates(inventoryPath, std::wstring(hash.begin(), hash.end()), root);
    };
    // The line shown for the declaration built at `line`: 0 when its source is reported as changed, -1 for anything else.
    auto shown = [&](unsigned int line, std::wstring* text = nullptr, DevToolsAuthoredLocation* location = nullptr) {
        std::wstring xaml;
        DevToolsAuthoredLocation read, located;
        const auto state = DevToolsAuthored_ReadElement(L"MainPage.xaml", line, &xaml, 1, L"TextBlock", L"", &read);
        const bool found = DevToolsAuthored_Locate(L"MainPage.xaml", line, 1, L"TextBlock", L"", &located);
        if (text) DevToolsAuthored_FindAttribute(xaml, L"Text", text);
        if (location) *location = read;
        if (state == DevToolsAuthoredState::Stale) return found ? -1 : 0;
        if (state != DevToolsAuthoredState::Available || !found || read.line != located.line || read.endLine != located.endLine ||
            read.endLine != read.line) return -1;
        return static_cast<int>(read.line);
    };
    const std::string a = "<TextBlock Text='A'/>", b = "<TextBlock Text='B'/>", c = "<TextBlock Text='C'/>";
    std::wstring text;

    build({ "<Grid>", a, b, c, "</Grid>" }, { 2, 3, 4 });
    write(sourcePath, join({ "<Grid>", a, b, c, "</Grid>", "<!-- note -->" }));
    Check(shown(2, &text) == 2 && text == L"A" && shown(4, &text) == 4 && text == L"C",
        "a comment added at the end of the file hides nothing");
    write(sourcePath, join({ "<Grid>", "<!-- note -->", "", a, b, c, "</Grid>" }));
    Check(shown(2, &text) == 4 && text == L"A" && shown(4, &text) == 6 && text == L"C",
        "lines added above move the declaration's line and keep its text");
    write(sourcePath, join({ "<Grid>", a, "<TextBlock Text='Changed'/>", "<Border/>", c, "</Grid>" }));
    Check(shown(2) == 2 && shown(3) == 0 && shown(4) == 5, "only the edited declaration is hidden");
    write(sourcePath, join({ "<Grid>", a, c, "</Grid>" }));
    Check(shown(2) == 2 && shown(3) == 0 && shown(4) == 3, "a deleted declaration is hidden and the next one moves up");
    write(sourcePath, join({ "<Grid>", a, "<!--", b, c, "</Grid>", "-->" }));
    Check(shown(2) == 2 && shown(3) == 0 && shown(4) == 0, "declarations that are now commented out are hidden");
    write(sourcePath, join({ "<Grid>", a, b, c, "</Grid>" }));
    Check(shown(3) == 3, "undoing the edit shows everything again");

    build({ "<Grid>", a, "<!-- one -->", b, "</Grid>" }, { 2, 4 });
    write(sourcePath, join({ "<Grid>", a, "<!-- one", b, "</Grid>", "-->" }));
    Check(shown(2) == 2 && shown(4) == 0, "a comment whose end moved down hides what it now covers");
    build({ "<Grid>", "<Border/>", b, "<!-- end -->", c, "</Grid>" }, { 3, 5 });
    write(sourcePath, join({ "<Grid>", "<!--", b, "<!-- end -->", c, "</Grid>" }));
    Check(shown(3) == 0, "an opened comment that pairs with a later end hides what it covers");
    build({ "<Grid>", a, "<![CDATA[]]>", b, "</Grid>" }, { 2, 4 });
    write(sourcePath, join({ "<Grid><![CDATA[", a, "<![CDATA[]]>", b, "</Grid>" }));
    Check(shown(2) == 0, "a declaration that is now CDATA text is hidden");
    write(sourcePath, join({ "<Grid><![CDATA[ <!-- ]]>", a, "<![CDATA[]]>", b, "</Grid>" }));
    Check(shown(2) == 2, "a comment mark inside CDATA text opens nothing");

    build({ "<Grid>", a, "</Grid>" }, { 2 });
    write(sourcePath, "<Grid>\n\r" + a + "\n</Grid>\n");
    Check(shown(2) == 3, "a carriage return on its own counts as a line");
    write(sourcePath, "<Grid>\r\n" + a + "\r\n</Grid>\r\n");
    Check(shown(2) == 2, "changing the line endings hides nothing");

    // The same tag is another type once its prefix means another namespace.
    const std::string local = "<local:TextBlock Text='L'/>";
    build({ "<Grid xmlns:local='using:Old'>", local, a, "</Grid>" }, { 2, 3 });
    write(sourcePath, join({ "<Grid xmlns:local='using:New'>", local, a, "</Grid>" }));
    Check(shown(2) == 0 && shown(3) == 3, "changing a prefix's namespace hides only the declarations that use it");
    write(sourcePath, join({ "<Grid xmlns:local='using:Old' xmlns:more='using:More'>", local, a, "</Grid>" }));
    Check(shown(2) == 2 && shown(3) == 3, "adding a prefix hides nothing below it");

    // Identical lines: the file alone can't tell which copy the running element came from.
    build({ "<Grid>", a, a, c, "</Grid>" }, { 2, 3, 4 });
    write(sourcePath, join({ "<Grid>", a, a, a, c, "</Grid>" }));
    Check(shown(2) == 0 && shown(3) == 0 && shown(4) == 5, "adding a copy of a line hides every copy");
    write(sourcePath, join({ "<Grid>", a, c, "</Grid>" }));
    Check(shown(2) == 0 && shown(3) == 0 && shown(4) == 3, "removing one of two copies hides both");
    build({ "<Grid>", b, c, b, "</Grid>" }, { 2, 3, 4 });
    write(sourcePath, join({ "<Grid>", a, b, "</Grid>" }));
    Check(shown(2) == 0 && shown(4) == 0, "the copy left after two edits is not assumed to be the last one");
    write(sourcePath, join({ "<Grid>", b, a, "</Grid>" }));
    Check(shown(2) == 0 && shown(4) == 0, "nor the first one");
    build({ "<Grid>", a, a, a, c, "</Grid>" }, { 2, 3, 4, 5 });
    write(sourcePath, join({ "<Grid>", a, a, c, "<Border/>", "</Grid>" }));
    Check(shown(2) == 0 && shown(3) == 0 && shown(4) == 0, "a deleted copy is not shown at the line of the next one");
    build({ "<Grid>", a, b, "  " + a, "</Grid>" }, { 2, 3 });
    write(sourcePath, join({ "<Grid>", a, "</Grid>" }));
    Check(shown(2) == 0, "a copy that differs only in indentation counts as a copy");

    const std::string open = "<TextBlock>", close = "</TextBlock>";
    build({ "<Grid>", open, "First", close + open, "Second", close, "</Grid>" }, { 2 });
    write(sourcePath, join({ "<Grid>", open, "Second", close, "</Grid>" }));
    Check(shown(2) == 0, "a copy that shares its line with another tag counts as a copy");
    build({ "<Grid>", open, "First", close, "<TextBlock>Second</TextBlock>", "</Grid>" }, { 2 });
    write(sourcePath, join({ "<Grid>", open, "Second", close, "</Grid>" }));
    Check(shown(2) == 0, "a copy that was spread over more lines counts as a copy");

    const std::string card = "<Card xmlns='using:App'>";
    build({ "<Grid xmlns='using:Xaml'>", a, card, "</Card>", b, "</Grid>" }, { 2, 5 });
    write(sourcePath, join({ "<Grid xmlns='using:Xaml'>", a, card, b, "</Card>", "</Grid>" }));
    Check(shown(2) == 2 && shown(5) == 0, "an element moved into another default namespace is hidden, and one above the edit is not");

    // Likely source also reports its parent's line, which the caller compares with the parent's own.
    const std::string likely = "\"attribution\":\"likely\",\"evidence\":\"Compiler artifacts are missing.\",";
    DevToolsAuthoredLocation location;
    build({ "<Grid>", "<Border>", a, "</Border>", "</Grid>" }, { 3 }, likely, ",\"parentLine\":2,\"parentType\":\"Border\"");
    write(sourcePath, join({ "<Grid>", "", "<Border>", a, "</Border>", "</Grid>" }));
    shown(3, nullptr, &location);
    Check(location.line == 4 && location.parentLine == 3, "likely source moves the parent's line too");
    write(sourcePath, join({ "<Grid>", "<Border Padding='4'>", a, "</Border>", "</Grid>" }));
    Check(shown(3) == 0, "likely source is hidden when its parent's line changed");

    DevToolsAuthored_Init(root, 0);
    DeleteFileW(sourcePath.c_str()); DeleteFileW((root + L"\\MainPage.xbf").c_str()); DeleteFileW(inventoryPath.c_str());
    DeleteFileW((root + L"\\MainWindow.xaml").c_str()); RemoveDirectoryW(root.c_str());
}

int RunAuthoredTests()
{
    std::printf("DevToolsAuthored tests -- one source read serves property values and full XAML\n");
    Test_ElementSpanIsReusableAndPreservesAuthoredText();
    Test_RecordedCoordinatesOutsideCurrentDeclaration();
    Test_HashCoveredCoordinates();
    Test_UniqueAuthoredLineCountsEveryOpeningSpan();
    Test_EditedSourceKeepsUntouchedDeclarations();
    Test_ClassDeclarationIdentity();
    Test_CanonicalContainmentAndSpellings();
    Test_SourceQualifiedAnchors();
    Test_ExactCommentTextAndHistoricalLabels();
    Test_SourceUnderTheRootIsFoundByItsPath();
    Test_CSharpCallSiteIsRedacted();
    return g_testFailures;
}

#ifdef WINAPP_DEVTOOLS_AUTHORED_TESTS_ONLY
int main()
{
    const int failures = RunAuthoredTests();
    std::printf("Authored/comments acceptance failures: %d\n", g_testFailures);
    return failures || g_testFailures ? 1 : 0;
}
#endif
