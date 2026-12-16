// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
#pragma once

#include <windows.h>
#include <pdh.h>
#include <pdhmsg.h>
#include <psapi.h>
#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <map>
#include <memory>
#include <string>
#include <thread>
#include <vector>
#include <winrt/base.h>
#pragma comment(lib, "pdh.lib")

namespace DevToolsPerformance
{
using Clock = std::chrono::steady_clock;
constexpr double BudgetMs = 1000.0 / 60;
constexpr double LimitSeconds = 30;
constexpr size_t MaxFrames = 9000;
constexpr size_t MaxRecordings = 5;

struct Frame
{
    double seconds, ms;
    bool Slow() const { return ms > BudgetMs; }
};

struct Sample
{
    double seconds, cpu, gpu, memory;
};

struct TreeCount
{
    size_t before = 0, after = 0;
    unsigned long long example = 0;
    std::wstring name;
};

struct Recording
{
    Clock::time_point start;
    double seconds = 0;
    std::vector<Frame> frames;
    std::vector<Sample> samples;
    std::map<std::wstring, TreeCount> types;
    size_t before = 0, after = 0;
    bool partialTree = false;
    size_t slow = 0;
    double longest = 0;

    double Elapsed() const { return std::chrono::duration<double>(Clock::now() - start).count(); }

    void AddFrame(double end, double ms)
    {
        // A render already in flight when Record was pressed is not part of this capture.
        if (ms < 0 || end * 1000 < ms || end > LimitSeconds || frames.size() >= MaxFrames) return;
        frames.push_back({ end, ms });
        if (frames.back().Slow()) ++slow;
        longest = (std::max)(longest, ms);
    }

    std::vector<size_t> Rows(bool slowOnly, bool byDuration) const
    {
        std::vector<size_t> rows;
        for (size_t i = 0; i < frames.size(); ++i)
            if (!slowOnly || frames[i].Slow()) rows.push_back(i);
        if (byDuration) std::stable_sort(rows.begin(), rows.end(),
            [&](size_t a, size_t b) { return frames[a].ms > frames[b].ms; });
        return rows;
    }

    Sample Nearest(double time) const
    {
        // The initial working set is valid immediately; CPU and GPU need a second reading.
        auto nearest = [&](double Sample::*field) {
            double distance = 0.55, value = -1;
            for (const auto& s : samples) {
                const double delta = std::abs(s.seconds - time);
                if (s.*field >= 0 && delta < distance) { distance = delta; value = s.*field; }
            }
            return value;
        };
        return { time, nearest(&Sample::cpu), nearest(&Sample::gpu), nearest(&Sample::memory) };
    }
};

inline long long ProcessTicks()
{
    FILETIME created{}, exited{}, kernel{}, user{};
    if (!GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user)) return -1;
    const auto ticks = [](FILETIME t) { return (static_cast<long long>(t.dwHighDateTime) << 32) + t.dwLowDateTime; };
    return ticks(kernel) + ticks(user);
}

inline double WorkingSet()
{
    PROCESS_MEMORY_COUNTERS counters{ sizeof(counters) };
    return K32GetProcessMemoryInfo(GetCurrentProcess(), &counters, sizeof(counters))
        ? counters.WorkingSetSize / 1048576.0 : -1;
}

inline double CpuPercent(long long previous, long long current, double elapsed, DWORD processors)
{
    if (previous < 0 || current < previous || elapsed <= 0 || !processors) return -1;
    return (std::min)(100.0, (current - previous) / (100000.0 * elapsed * processors));
}

// Counter discovery and collection can block. The worker owns the query, never XAML or the recording.
// A missing engine is not an idle engine. Consume each reading once, without repeating stale values.
struct GpuProbe
{
    winrt::handle stop{ CreateEventW(nullptr, TRUE, FALSE, nullptr) };
    std::atomic<double> latest{ -1 };

    void Run()
    {
        PDH_HQUERY query{};
        if (PdhOpenQueryW(nullptr, 0, &query) != ERROR_SUCCESS) return;
        const std::unique_ptr<void, decltype(&PdhCloseQuery)> close(query, PdhCloseQuery);
        PDH_HCOUNTER counter{};
        if (PdhAddEnglishCounterW(query, L"\\GPU Engine(*)\\Utilization Percentage", 0, &counter) != ERROR_SUCCESS ||
            PdhCollectQueryData(query) != ERROR_SUCCESS) return;
        const auto prefix = L"pid_" + std::to_wstring(GetCurrentProcessId()) + L"_";
        std::vector<BYTE> buffer;
        const auto deadline = Clock::now() + std::chrono::duration<double>(LimitSeconds);
        while (WaitForSingleObject(stop.get(), 450) == WAIT_TIMEOUT && Clock::now() < deadline) {
            if (PdhCollectQueryData(query) != ERROR_SUCCESS) continue;
            DWORD bytes = 0, count = 0;
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, &bytes, &count, nullptr) != PDH_MORE_DATA) continue;
            buffer.resize(bytes);
            auto items = reinterpret_cast<PDH_FMT_COUNTERVALUE_ITEM_W*>(buffer.data());
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, &bytes, &count, items) != ERROR_SUCCESS) continue;
            double busiest = -1;
            for (DWORD i = 0; i < count; ++i) {
                const auto& value = items[i].FmtValue;
                if ((value.CStatus == PDH_CSTATUS_VALID_DATA || value.CStatus == PDH_CSTATUS_NEW_DATA) &&
                    wcsncmp(items[i].szName, prefix.c_str(), prefix.size()) == 0)
                    busiest = (std::max)(busiest, value.doubleValue);
            }
            latest.store(busiest);
        }
    }
};
}
