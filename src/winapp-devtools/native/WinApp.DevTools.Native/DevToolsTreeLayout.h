// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#pragma once

#include <cstddef>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace DevToolsTreeLayout {

constexpr int kIndentStep       = 12;  // px per level, first kIndentFullLevels levels
constexpr int kIndentFullLevels = 8;
constexpr int kIndentTailStep   = 3;   // px per level beyond that
constexpr int kIndentMaxPx      = 168;

int IndentPxForLevel(int level);
const wchar_t* TypeIconGlyph(const std::wstring& shortType);

double RevealVerticalOffset(double offset, double viewport, double scrollable, double top, double height);

std::wstring NormalizeTreeFilterQuery(const std::wstring& query);
std::wstring BuildTreeFilterLabel(const std::wstring& type, const std::wstring& name,
                                  const std::wstring& preview);
bool TreeFilterMatches(const std::wstring& type, const std::wstring& name,
                       const std::wstring& preview, const std::wstring& normalizedQuery);

constexpr unsigned long long kIdentitySeed = 1469598103934665603ULL; // FNV-1a 64-bit offset basis

// `reactor` is the Reactor identity of the element (ReactorIdentity), empty for an element Reactor did not create, so
// a XAML element's segment is unchanged.
std::wstring IdentitySegment(const std::wstring& type, const std::wstring& name, int sameTypeOrdinal,
                             const std::wstring& reactor = std::wstring());

// What tells one Reactor element from another at the same place in the tree, stable across re-renders: the
// component it mounts (or its element kind), then its key, or its call site when it has no key. A different component
// rendered at the same position after navigation or a conditional therefore gets a different selector.
std::wstring ReactorIdentity(const std::wstring& label, const std::wstring& key, const std::wstring& site);

// Fold one segment into the parent's identity value (FNV-1a over the segment's UTF-16 code units).
unsigned long long IdentityFold(unsigned long long parentValue, const std::wstring& segment);

// The wire spelling of an identity: kIdentityHexDigits lowercase hex digits.
// 40-bit identities keep large visual-tree selector collisions rare enough to reject ambiguity.
constexpr int kIdentityHexDigits = 10;
std::wstring IdentityToken(unsigned long long value);

constexpr int kDefaultExpandDepth = 5;
constexpr int kMaxAutoExpandDepth = 12;

struct Row
{
    int          depth = 0;
    bool         appAuthored = false;
    std::wstring shortType;
};

struct A11yRow
{
    int  level = 0;          // 1-based; 0 when the row is excluded from the current view
    int  positionInSet = 0;  // 1-based sibling ordinal within the current view
    int  sizeOfSet = 0;      // sibling count within the current view
    bool branch = false;     // true when the next in-view row is a descendant
};

std::vector<Row> BuildRows(size_t count,
                           const std::vector<int>& depths,
                           const std::vector<char>& appAuthored,
                           const std::vector<std::wstring>& shortTypes);

std::vector<size_t> SelectRenderRows(const std::vector<Row>& rows, size_t cap, bool appOnly);

bool IsChromeCollapseType(const std::wstring& shortType);

// True when the "Just my XAML" filter excludes row `j` from the current view.
bool RowHiddenByJmx(const std::vector<Row>& rows, size_t j, bool jmxActive);

// Initial collapsed state for every row, for the CURRENT view. Returns one flag per row.
// Collapse depth is measured from the first app-authored ancestor so framework chrome does not hide app content.
std::vector<char> ComputeCollapse(const std::vector<Row>& rows, bool jmxActive);

std::vector<int> ComputeViewDepths(const std::vector<Row>& rows, bool jmxActive);

std::vector<A11yRow> ComputeA11yRows(const std::vector<Row>& rows, bool jmxActive);

std::vector<char> ComputeVisibility(const std::vector<Row>& rows, const std::vector<char>& collapsed,
                                    bool jmxActive);

constexpr size_t kNoRow = static_cast<size_t>(-1);

std::vector<size_t> ComputeVisibleParents(const std::vector<Row>& rows, const std::vector<char>& visible);

// Walk full census depth, not rendered rows; JMX-filtered views omit the framework rows that bridge ancestors.
size_t NearestAppAuthoredAncestor(const std::vector<Row>& rows, size_t target);

// Expand ancestors relationally because filtered-out rows make exact depth steps disappear.
void ExpandAncestors(const std::vector<Row>& rows, std::vector<char>& collapsed, size_t target,
                     bool jmxActive);

// Restore collapse by stable wire key, never by row index; rebuilds can reorder the tree.
size_t RestoreCollapseByKey(const std::vector<unsigned long long>& oldKeys,
                            const std::vector<char>& oldCollapsed,
                            const std::vector<unsigned long long>& newKeys,
                            std::vector<char>& newCollapsed);

// One step of a Reactor element's identity, the path from its root. A key, C# name or component names a step; siblings
// that share it stay ambiguous. A step nothing names is a kind of element at a place among its siblings, which does not
// say which one it is.
std::wstring IdentityStep(const std::wstring& label, const std::wstring& name, bool component, unsigned int place);
// Whether the element's own step is named. A place alone can be another element's once the tree changes.
bool NamesElement(std::wstring_view identity);
// Whether the named steps of two identities differ: the control shows another element, not the same one at another place.
bool ShowsAnotherElement(std::wstring_view was, std::wstring_view now);

// A row of one tree snapshot: its wire and its element's identity (empty when Reactor did not create it).
using IdentifiedRow = std::pair<unsigned long long, std::wstring_view>;

// The row that shows the selected element after a refresh. Reactor can render an element into another control (a reorder
// of elements without keys reuses each control where it is), so when the selected control shows another element, the
// selected one is found again by its identity. The selection moves only when that identity named one row before and names
// one now; otherwise it stays on its control.
unsigned long long FollowSelection(const std::vector<IdentifiedRow>& before, const std::vector<IdentifiedRow>& after,
                                   unsigned long long selected);

// Keep the two nearest ancestors ("… › Grid › Parent"); callers show the full chain in a tooltip.
std::wstring ElideBreadcrumb(const std::wstring& full, size_t& outSegments);

} // namespace DevToolsTreeLayout
