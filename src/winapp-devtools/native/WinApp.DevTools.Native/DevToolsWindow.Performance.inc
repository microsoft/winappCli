// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
// Part of DevToolsWindow.cpp; included into that translation unit, not compiled on its own.

namespace PerformancePage
{
using namespace DevToolsPerformance;
namespace Composition = winrt::Microsoft::UI::Composition;
namespace Shapes = winrt::Microsoft::UI::Xaml::Shapes;
using Point = winrt::Windows::Foundation::Point;
using Object = winrt::Windows::Foundation::IInspectable;

struct SnapshotRow
{
    std::wstring type, count, example;
    InstanceHandle wire;
};

struct State
{
    DevToolsXC::Grid root{ nullptr };
    DevToolsD::DispatcherQueueTimer timer{ nullptr };
    Composition::Visual pulsingIcon{ nullptr };
    DevToolsXM::CompositionTarget::Rendered_revoker rendered;
    std::shared_ptr<GpuProbe> gpu;
    long long lastCpu = -1;
    std::vector<Recording> history;
    size_t selected = 0;
    unsigned number = 0;
    std::vector<size_t> rows;
    std::vector<SnapshotRow> snapshotRows;
    bool updating = false;
    bool timeline = true;
};
static State page;

static bool Current(unsigned gen)
{
    return gen == g_route1Gen && page.root;
}

template<typename T = DevToolsX::FrameworkElement>
static T Part(const wchar_t* name)
{
    return page.root.FindName(name).as<T>();
}

static void Show(const wchar_t* name, bool visible)
{
    Part(name).Visibility(visible ? DevToolsX::Visibility::Visible : DevToolsX::Visibility::Collapsed);
}

static void Text(const wchar_t* name, const std::wstring& value)
{
    Part<DevToolsXC::TextBlock>(name).Text(value);
}

static void Message(const std::wstring& value)
{
    Text(L"Message", value);
    Show(L"Message", !value.empty());
}

static std::wstring Value(double value, const wchar_t* unit, int digits = 1)
{
    if (value < 0) return L"Unavailable";
    wchar_t buffer[64]{};
    swprintf_s(buffer, L"%.*f%s", digits, value, unit);
    return buffer;
}

static void Snapshot(Recording& recording, bool atStart)
{
    std::vector<DevToolsWindowNode> nodes;
    size_t total = 0;
    if (g_ctx.snapshotFn) g_ctx.snapshotFn(nodes, total);
    (atStart ? recording.before : recording.after) = nodes.size();
    recording.partialTree |= nodes.size() < total;
    for (const auto& node : nodes) {
        auto& type = recording.types[node.type];
        if (atStart) ++type.before;
        else {
            ++type.after;
            if (!type.example || (type.name.empty() && !node.name.empty())) {
                type.example = node.handle;
                type.name = node.name;
            }
        }
    }
}

static void SampleProcess(Recording& recording)
{
    const auto ticks = ProcessTicks();
    const double elapsed = recording.seconds - (recording.samples.empty() ? 0 : recording.samples.back().seconds);
    const double cpu = CpuPercent(page.lastCpu, ticks, elapsed, GetActiveProcessorCount(ALL_PROCESSOR_GROUPS));
    page.lastCpu = ticks;
    recording.samples.push_back({ recording.seconds, cpu, page.gpu ? page.gpu->latest.exchange(-1) : -1, WorkingSet() });
}

static void PositionCursor(const Recording& recording, const Frame* frame)
{
    const auto plot = Part(L"Plot");
    const auto cursor = Part<Shapes::Line>(L"Cursor");
    Show(L"Cursor", frame != nullptr);
    if (frame && recording.seconds > 0) {
        const double x = plot.ActualWidth() * frame->seconds / recording.seconds;
        cursor.X1(x); cursor.X2(x); cursor.Y2(plot.ActualHeight());
    }
    const auto sample = recording.Nearest(frame ? frame->seconds : recording.seconds);
    Text(L"FrameValue", frame ? Value(frame->ms, L" ms") : L"");
    Text(L"CpuValue", sample.cpu < 0 ? L"" : Value(sample.cpu, L"%"));
    Text(L"GpuValue", sample.gpu < 0 ? L"" : Value(sample.gpu, L"%"));
    Text(L"MemoryValue", sample.memory < 0 ? L"" : Value(sample.memory, L" MiB", 0));
}

static const Frame* SelectedFrame(const Recording& recording)
{
    const auto index = static_cast<size_t>(Part<DevToolsXC::ListView>(L"FrameList").SelectedIndex());
    return index < page.rows.size() ? &recording.frames[page.rows[index]] : nullptr;
}

static void Draw()
{
    if (page.timer || page.history.empty()) return;
    const auto& r = page.history[page.selected];
    const auto plot = Part(L"Plot");
    const double width = plot.ActualWidth(), unit = plot.ActualHeight() / 5;
    if (width < 4 || unit < 4) return;
    const double scale = width / (std::max)(r.seconds, 0.001);
    const double frameScale = (2 * unit - 6) / (std::max)(BudgetMs * 1.5, r.longest);
    const auto budget = Part<Shapes::Line>(L"Budget");
    budget.X2(width);
    budget.Y1(2 * unit - BudgetMs * frameScale);
    budget.Y2(budget.Y1());

    // Draw the peak of each time bucket, never the average: one expensive frame must remain visible.
    std::vector<Frame> peaks((std::min)(200u, static_cast<unsigned>(width / 4)));
    for (auto& f : r.frames) {
        auto& peak = peaks[(std::min)(peaks.size() - 1, static_cast<size_t>(f.seconds * scale / width * peaks.size()))];
        if (peak.ms < f.ms) peak = f;
    }
    DevToolsXM::GeometryGroup normal, slow;
    for (const auto& f : peaks) {
        if (f.ms <= 0) continue;
        const float x = static_cast<float>(std::clamp(f.seconds * scale, 2.0, width - 2));
        DevToolsXM::LineGeometry bar;
        bar.StartPoint({ x, static_cast<float>(2 * unit) });
        bar.EndPoint({ x, static_cast<float>(2 * unit - (std::max)(1.0, f.ms * frameScale)) });
        (f.Slow() ? slow : normal).Children().Append(bar);
    }
    Part<Shapes::Path>(L"Frames").Data(normal);
    Part<Shapes::Path>(L"Slow").Data(slow);
    auto track = [&](const wchar_t* name, int row, double Sample::*field) {
        double peak = 1;
        for (const auto& s : r.samples) peak = (std::max)(peak, s.*field);
        DevToolsXM::PathGeometry path;
        DevToolsXM::PathFigure line{ nullptr };
        for (const auto& s : r.samples) {
            if (s.*field < 0) { line = nullptr; continue; }
            Point point{ static_cast<float>(s.seconds * scale),
                         static_cast<float>(row * unit - 3 - (unit - 6) * (s.*field) / peak) };
            if (!line) {
                line = DevToolsXM::PathFigure();
                line.StartPoint(point);
                path.Figures().Append(line);
            } else {
                DevToolsXM::LineSegment segment;
                segment.Point(point);
                line.Segments().Append(segment);
            }
        }
        Part<Shapes::Path>(name).Data(path);
    };
    track(L"Cpu", 3, &Sample::cpu);
    track(L"Gpu", 4, &Sample::gpu);
    track(L"Memory", 5, &Sample::memory);
    PositionCursor(r, SelectedFrame(r));
}

static void LayoutTimeline()
{
    const auto results = Part(L"Results");
    const bool fits = results.ActualHeight() >= 420;
    const bool visible = fits && page.timeline;
    Show(L"TimelineToggle", fits);
    Show(L"Timeline", visible);
    Part<DevToolsXC::FontIcon>(L"TimelineIcon").Glyph(visible ? L"\uE70E" : L"\uE70D");
    Part<DevToolsXC::RowDefinition>(L"PlotRow").Height({ visible ? 1.0 : 0.0, DevToolsX::GridUnitType::Star });
}

static void FrameDetail()
{
    const auto& r = page.history[page.selected];
    const auto f = SelectedFrame(r);
    PositionCursor(r, f);
    Show(L"Detail", f != nullptr);
    if (!f) return;
    Text(L"FrameDetail", Value(std::abs(f->ms - BudgetMs), L" ms", 2) +
        (f->Slow() ? L" over budget" : L" under budget"));
}

static void PopulateFrames()
{
    const auto& r = page.history[page.selected];
    page.rows = r.Rows(Part<DevToolsXC::ComboBox>(L"Filter").SelectedIndex() == 0,
                       Part<DevToolsXC::ComboBox>(L"Sort").SelectedIndex() == 0);
    std::vector<Object> items;
    items.reserve(page.rows.size());
    for (size_t i : page.rows) {
        const auto& f = r.frames[i];
        items.push_back(winrt::box_value(winrt::hstring(Value(f.seconds, L" s", 3) + L"      " + Value(f.ms, L" ms", 2))));
    }
    const auto list = Part<DevToolsXC::ListView>(L"FrameList");
    list.ItemsSource(winrt::single_threaded_vector<Object>(std::move(items)));
    list.SelectedIndex(page.rows.empty() ? -1 : 0);
    Show(L"NoFrames", page.rows.empty());
    Text(L"NoFrames", r.frames.empty() ? L"No frames recorded. Try interacting with the app." :
        L"No slow frames. Choose All frames.");
    FrameDetail();
}

static void PopulateSnapshots()
{
    const auto& r = page.history[page.selected];
    auto counts = [](size_t before, size_t after) {
        return before == after ? std::to_wstring(after) : std::to_wstring(before) + L" \u2192 " + std::to_wstring(after);
    };
    Text(L"SnapshotSummary", counts(r.before, r.after) + (r.after == 1 ? L" element" : L" elements") + L" in the visual tree" +
        (r.partialTree ? L" (partial)" : L""));
    std::vector<decltype(r.types)::const_iterator> types;
    for (auto it = r.types.begin(); it != r.types.end(); ++it) types.push_back(it);
    auto change = [](const TreeCount& t) { return static_cast<long long>(t.after) - static_cast<long long>(t.before); };
    std::stable_sort(types.begin(), types.end(), [&](auto a, auto b) {
        return change(a->second) > change(b->second);
    });
    std::vector<Object> items;
    page.snapshotRows.clear();
    for (const auto& it : types) {
        const auto& t = it->second;
        const auto& row = page.snapshotRows.emplace_back(ShortType(it->first), counts(t.before, t.after), t.name, t.example);
        std::wstring label = row.type + L", count: " + row.count;
        if (!row.example.empty()) label += L", example: " + row.example;
        items.push_back(winrt::box_value(winrt::hstring(label)));
    }
    const auto list = Part<DevToolsXC::ListView>(L"Types");
    list.ItemsSource(winrt::single_threaded_vector<Object>(std::move(items)));
    list.SelectedIndex(page.snapshotRows.empty() ? -1 : 0);
    Part<DevToolsXC::Button>(L"ShowTree").IsEnabled(!page.snapshotRows.empty() && page.snapshotRows.front().wire != 0);
}

static void ShowSection()
{
    const auto selected = Part<DevToolsXC::SelectorBar>(L"Sections").SelectedItem();
    const bool snapshots = selected == Part(L"SnapshotsTab");
    const bool launch = selected == Part(L"LaunchTab");
    Show(L"FramePanel", !snapshots && !launch);
    Show(L"SnapshotPanel", snapshots);
    Show(L"LaunchPanel", launch);
}

static void DisplayRecording()
{
    page.updating = true;
    const auto& r = page.history[page.selected];
    Part<DevToolsXC::ComboBox>(L"Filter").SelectedIndex(r.slow ? 0 : 1);
    PopulateFrames();
    PopulateSnapshots();
    auto totals = Value(r.seconds, L" s");
    if (!r.frames.empty()) {
        totals += L"   \u00B7   " + std::to_wstring(r.frames.size()) + (r.frames.size() == 1 ? L" frame" : L" frames") + L"   \u00B7   ";
        if (!r.slow) totals += L"0 slow";
    }
    Part<DevToolsXDoc::Run>(L"SummaryTotals").Text(totals);
    Part<DevToolsXDoc::Run>(L"SummarySlow").Text(r.slow ? std::to_wstring(r.slow) + L" slow" : L"");
    Part<DevToolsXDoc::Run>(L"SummaryLongestLabel").Text(r.frames.empty() ? L"" : L"   \u00B7   Longest ");
    Part<DevToolsXDoc::Run>(L"SummaryLongest").Text(r.frames.empty() ? L"" : Value(r.longest, L" ms"));
    Text(L"EndTime", Value(r.seconds, L" s"));
    Draw();
    ShowSection();
    page.updating = false;
}

static void UpdateRecordingPulse()
{
    try {
        if (!page.timer || g_inspectorView != InspectorView::Performance) {
            if (page.pulsingIcon) std::exchange(page.pulsingIcon, nullptr).StopAnimation(L"Opacity");
            return;
        }
        if (page.pulsingIcon || !winrt::Windows::UI::ViewManagement::UISettings().AnimationsEnabled()) return;

        // Animate on the compositor so the pulse doesn't add XAML frames to the recording.
        const auto icon = DevToolsX::Hosting::ElementCompositionPreview::GetElementVisual(Part(L"RecordingIcon"));
        const auto compositor = icon.Compositor();
        const auto ease = compositor.CreateCubicBezierEasingFunction({ 0.42f, 0.0f }, { 0.58f, 1.0f });
        const auto pulse = compositor.CreateScalarKeyFrameAnimation();
        pulse.InsertKeyFrame(0.0f, 1.0f);
        pulse.InsertKeyFrame(0.5f, 0.6f, ease);
        pulse.InsertKeyFrame(1.0f, 1.0f, ease);
        pulse.Duration(std::chrono::milliseconds(1800));
        pulse.IterationBehavior(Composition::AnimationIterationBehavior::Forever);
        pulse.StopBehavior(Composition::AnimationStopBehavior::SetToInitialValue);
        icon.StartAnimation(L"Opacity", pulse);
        page.pulsingIcon = icon;
    } catch (const winrt::hresult_error& e) {
        DevToolsOverlayLog(L"route1.performance recording pulse failed hr=0x%08X", e.code().value);
    }
}

static void EndCapture()
{
    page.rendered.revoke();
    if (page.gpu) {
        SetEvent(page.gpu->stop.get());
        page.gpu.reset();
    }
    if (page.timer) {
        auto timer = std::exchange(page.timer, nullptr);
        UpdateRecordingPulse();
        DevToolsOverlay_SetRecording(false);
        timer.Stop();
    }
}

static void SetCommands(bool recording)
{
    Part<DevToolsXC::FontIcon>(L"RecordIcon").Glyph(recording ? L"\uE71A" : L"\uE7C8");
    Text(L"RecordLabel", recording ? L"Stop" : L"Record");
    DevToolsXA::AutomationProperties::SetName(Part(L"Record"), recording ? L"Stop recording" : L"Record");
    Show(L"Intro", page.history.empty());
    Show(L"Results", !recording && !page.history.empty());
    Show(L"RecordingHint", recording);
    Show(L"History", !page.history.empty());
    Part<DevToolsXC::ComboBox>(L"History").IsEnabled(!recording);
    DevToolsOverlay_SetRecording(recording);
}

static void Stop()
{
    if (!page.timer) return;
    auto& r = page.history.back();
    r.seconds = (std::min)(LimitSeconds, r.Elapsed());
    if (r.samples.empty() || r.seconds - r.samples.back().seconds > 0.05) SampleProcess(r);
    EndCapture();
    Snapshot(r, false);
    SetCommands(false);
    DisplayRecording();
}

static void Start()
{
    Recording fresh;
    Snapshot(fresh, true);
    fresh.frames.reserve(MaxFrames);
    page.timer = page.root.DispatcherQueue().CreateTimer();
    page.timer.Interval(std::chrono::milliseconds(500));
    page.timer.Tick([gen = g_route1Gen](DevToolsD::DispatcherQueueTimer const& sender, auto&&) {
        if (gen != g_route1Gen || sender != page.timer) return;
        try {
            auto& r = page.history.back();
            r.seconds = r.Elapsed();
            if (r.seconds >= LimitSeconds || r.frames.size() >= MaxFrames) { Stop(); return; }
            // Even a clock or a chart repaint would add a WinUI render to the trace.
            SampleProcess(r);
        } catch (const winrt::hresult_error& e) {
            EndCapture();
            DevToolsOverlayLog(L"route1.performance update failed hr=0x%08X", e.code().value);
            SetCommands(false);
            Message(L"Could not update the recording. Try recording again.");
        }
    });
    const auto history = Part<DevToolsXC::ComboBox>(L"History");
    page.updating = true;
    if (page.history.size() == MaxRecordings) {
        page.history.erase(page.history.begin());
        history.Items().RemoveAt(0);
    }
    page.selected = page.history.size();
    page.history.push_back(std::move(fresh));
    history.Items().Append(winrt::box_value(winrt::hstring(L"Recording " + std::to_wstring(++page.number))));
    history.SelectedIndex(static_cast<int>(page.selected));
    page.rows.clear();
    Part<DevToolsXC::SelectorBar>(L"Sections").SelectedItem(Part<DevToolsXC::SelectorBarItem>(L"FramesTab"));
    SetCommands(true);
    UpdateRecordingPulse();
    Message(L"");
    page.updating = false;
    page.gpu = std::make_shared<GpuProbe>();
    if (page.gpu->stop) {
        try {
            std::thread([probe = page.gpu] {
                try { probe->Run(); }
                catch (const std::bad_alloc&) { DevToolsOverlayLog(L"route1.performance GPU counter allocation failed"); }
            }).detach();
        } catch (const std::system_error& e) {
            DevToolsOverlayLog(L"route1.performance GPU worker failed error=%d", e.code().value());
        }
    }
    auto& r = page.history.back();
    r.start = Clock::now();
    page.lastCpu = -1;
    SampleProcess(r);
    // The callback only appends a measurement. Updating XAML here would request another frame.
    page.rendered = DevToolsXM::CompositionTarget::Rendered(winrt::auto_revoke,
        [gen = g_route1Gen](auto&&, const DevToolsXM::RenderedEventArgs& args) {
            if (gen != g_route1Gen || !page.timer) return;
            auto& current = page.history.back();
            current.AddFrame(current.Elapsed(), std::chrono::duration<double, std::milli>(args.FrameDuration()).count());
        });
    page.timer.Start();
}

static void Toggle()
{
    if (!page.root) return;
    try {
        if (page.timer) Stop();
        else Start();
    } catch (const winrt::hresult_error& e) {
        EndCapture();
        page.updating = false;
        DevToolsOverlayLog(L"route1.performance recording failed hr=0x%08X", e.code().value);
        SetCommands(false);
        Message(L"WinUI couldn't record this app. Close and reopen DevTools to retry.");
    }
}

static void Wire()
{
    const auto gen = g_route1Gen;
    Part<DevToolsXC::Button>(L"Record").Click([gen](auto&&, auto&&) {
        if (Current(gen)) Toggle();
    });
    Part<DevToolsXC::ComboBox>(L"History").SelectionChanged([gen](auto&&, auto&&) {
        if (!Current(gen) || page.updating || page.timer) return;
        const auto index = static_cast<size_t>(Part<DevToolsXC::ComboBox>(L"History").SelectedIndex());
        if (index >= page.history.size()) return;
        page.selected = index;
        Message(L"");
        DisplayRecording();
    });
    Part<DevToolsXC::SelectorBar>(L"Sections").SelectionChanged([gen](auto&&, auto&&) {
        if (!Current(gen) || page.updating) return;
        Message(L"");
        ShowSection();
    });
    for (auto name : { L"Sort", L"Filter" }) {
        Part<DevToolsXC::ComboBox>(name).SelectionChanged([gen](auto&&, auto&&) {
            if (!Current(gen) || page.updating || page.history.empty() || page.timer) return;
            PopulateFrames();
        });
    }
    Part<DevToolsXC::ListView>(L"FrameList").ContainerContentChanging(
        [gen](auto&&, const DevToolsXC::ContainerContentChangingEventArgs& args) {
            if (!Current(gen) || args.InRecycleQueue() || static_cast<size_t>(args.ItemIndex()) >= page.rows.size()) return;
            const auto row = args.ItemContainer().ContentTemplateRoot().try_as<DevToolsXC::Grid>();
            if (!row) return;
            const auto& r = page.history[page.selected];
            const auto& f = r.frames[page.rows[args.ItemIndex()]];
            row.FindName(L"Time").as<DevToolsXC::TextBlock>().Text(Value(f.seconds, L" s", 3));
            row.FindName(L"Length").as<DevToolsXC::TextBlock>().Text(Value(f.ms, L" ms", 2));
            row.FindName(L"Duration").as<DevToolsXC::ProgressBar>().Value(f.ms * 100 / (std::max)(BudgetMs, r.longest));
        });
    Part<DevToolsXC::ListView>(L"FrameList").SelectionChanged([gen](auto&&, auto&&) {
        if (!Current(gen) || page.updating || page.history.empty() || page.timer) return;
        Message(L"");
        FrameDetail();
    });
    const auto types = Part<DevToolsXC::ListView>(L"Types");
    types.ContainerContentChanging([gen](auto&&, const DevToolsXC::ContainerContentChangingEventArgs& args) {
        if (!Current(gen) || args.InRecycleQueue() || static_cast<size_t>(args.ItemIndex()) >= page.snapshotRows.size()) return;
        const auto row = args.ItemContainer().ContentTemplateRoot().try_as<DevToolsXC::Grid>();
        if (!row) return;
        const auto& item = page.snapshotRows[args.ItemIndex()];
        row.FindName(L"TypeName").as<DevToolsXC::TextBlock>().Text(item.type);
        row.FindName(L"TypeCount").as<DevToolsXC::TextBlock>().Text(item.count);
        row.FindName(L"ExampleName").as<DevToolsXC::TextBlock>().Text(item.example);
    });
    types.SelectionChanged([gen](auto&&, auto&&) {
        if (!Current(gen) || page.updating) return;
        const auto index = static_cast<size_t>(Part<DevToolsXC::ListView>(L"Types").SelectedIndex());
        Part<DevToolsXC::Button>(L"ShowTree").IsEnabled(index < page.snapshotRows.size() && page.snapshotRows[index].wire != 0);
    });
    Part<DevToolsXC::Button>(L"ShowTree").Click([gen](auto&&, auto&&) {
        if (!Current(gen)) return;
        const auto index = static_cast<size_t>(Part<DevToolsXC::ListView>(L"Types").SelectedIndex());
        if (index >= page.snapshotRows.size()) return;
        const auto wire = page.snapshotRows[index].wire;
        if (!g_ctx.wireLiveFn || !g_ctx.wireLiveFn(wire)) {
            Message(L"This example is no longer in the app. Record again to update the snapshots.");
            return;
        }
        SelectNodeByWire(wire);
        if (g_selectedWire != wire) { Message(L"The visual tree can't show this example."); return; }
        SetInspectorView(InspectorView::Tree);
        RevealSelectedRowAfterViewChange();
    });
    Part<DevToolsXC::Button>(L"Copy").Click([gen](auto&&, auto&&) {
        if (!Current(gen) || page.history.empty()) return;
        const auto& r = page.history[page.selected];
        const auto f = SelectedFrame(r);
        if (!f) return;
        const auto sample = r.Nearest(f->seconds);
        std::wstring text = L"Investigate this WinUI frame: " + Value(f->ms, L" ms", 2) +
            L" at " + Value(f->seconds, L" s", 3) + L" (60 Hz budget: 16.7 ms).";
        if (sample.cpu >= 0 || sample.gpu >= 0 || sample.memory >= 0) text += L" Nearby process readings:";
        if (sample.cpu >= 0) text += L" CPU " + Value(sample.cpu, L"%") + L".";
        if (sample.gpu >= 0) text += L" Busiest GPU engine " + Value(sample.gpu, L"%") + L".";
        if (sample.memory >= 0) text += L" Working set " + Value(sample.memory, L" MiB") + L".";
        text += L" Measurements include DevTools. No per-element timings.";
        Message(CopyTextToClipboard(text) ? L"Copied." : L"Couldn't copy. Try again.");
    });
    Part(L"Plot").SizeChanged([gen](auto&&, auto&&) {
        if (Current(gen)) Draw();
    });
    Part(L"Plot").Tapped([gen](auto&&, const DevToolsXI::TappedRoutedEventArgs& args) {
        if (!Current(gen) || page.timer || page.rows.empty()) return;
        const auto plot = Part(L"Plot");
        const auto& r = page.history[page.selected];
        const double time = r.seconds * args.GetPosition(plot).X / (std::max)(plot.ActualWidth(), 1.0);
        auto nearest = std::min_element(page.rows.begin(), page.rows.end(), [&](size_t a, size_t b) {
            return std::abs(r.frames[a].seconds - time) < std::abs(r.frames[b].seconds - time);
        });
        Part<DevToolsXC::SelectorBar>(L"Sections").SelectedItem(Part<DevToolsXC::SelectorBarItem>(L"FramesTab"));
        const auto list = Part<DevToolsXC::ListView>(L"FrameList");
        list.SelectedIndex(static_cast<int>(nearest - page.rows.begin()));
        list.ScrollIntoView(list.SelectedItem());
    });
    Part(L"Results").SizeChanged([gen](auto&&, auto&&) {
        if (Current(gen)) LayoutTimeline();
    });
    Part<DevToolsXC::Button>(L"TimelineToggle").Click([gen](auto&&, auto&&) {
        if (!Current(gen)) return;
        page.timeline = !page.timeline;
        LayoutTimeline();
    });
}
}

static void EnsurePerformancePage()
{
    using namespace PerformancePage;
    if (page.root) return;
    try {
        page.root = DevToolsXMk::XamlReader::Load(DevToolsXaml::Performance).as<DevToolsXC::Grid>();
        Wire();
        g_shell.performancePage.Children().Clear();
        g_shell.performancePage.Children().Append(page.root);
    } catch (const winrt::hresult_error& e) {
        page.root = nullptr;
        DevToolsOverlayLog(L"route1.performance page failed hr=0x%08X %s", e.code().value, e.message().c_str());
        DevToolsXC::TextBlock error;
        error.Text(L"Couldn't load Performance in this app's WinUI runtime.");
        g_shell.performancePage.Children().Clear();
        g_shell.performancePage.Children().Append(error);
    }
}

static void StopPerformanceRecording()
{
    if (PerformancePage::page.timer) PerformancePage::Toggle();
}

static void ResetPerformancePage()
{
    PerformancePage::EndCapture();
    PerformancePage::page = {};
}

void DevToolsWindow_TogglePerformanceRecording()
{
    if (!DevToolsWindow_IsOpen()) return;
    SetInspectorView(InspectorView::Performance);
    PerformancePage::Toggle();
}
