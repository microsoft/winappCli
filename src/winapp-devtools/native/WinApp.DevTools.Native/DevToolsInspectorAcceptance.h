// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.
#pragma once

#include <windows.h>
#include <algorithm>
#include <cmath>
#include <cwchar>
#include <cwctype>
#include <string>

namespace DevToolsInspector
{
    // With the 48 DIP rail beside it, this keeps the rail and tree at the 420 DIP the tree alone had before.
    inline constexpr double kDefaultTreeWidth = 372.0;

    inline double TreeWidth(double requested, double available)
    {
        const double maximum = (std::max)(0.0, available - 6.0 - 300.0);
        return (std::clamp)(requested, (std::min)(220.0, maximum), maximum);
    }

    inline double PopupOffset(double currentOffset, double measuredOrigin)
    {
        return currentOffset - measuredOrigin;
    }

    // F5 always rereads the tree; the properties pane is reread too unless that would discard an edit in progress.
    // Focus on a pane row or an expanded editor is not an edit.
    inline bool RefreshPaneOnSnapshot(bool typingInEditor, bool pendingEdit)
    {
        return !typingInEditor && !pendingEdit;
    }

    inline bool ParseNumber(const std::wstring& value, double* number)
    {
        wchar_t* end = nullptr;
        *number = std::wcstod(value.c_str(), &end);
        if (end == value.c_str()) return false;
        while (*end && std::iswspace(*end)) ++end;
        return !*end;
    }

    inline bool NegativeDimension(const std::wstring& property, const std::wstring& value)
    {
        if (property != L"Width" && property != L"Height" &&
            property != L"MinWidth" && property != L"MinHeight" &&
            property != L"MaxWidth" && property != L"MaxHeight") return false;
        double number = 0.0;
        return ParseNumber(value, &number) && number < 0.0;
    }

    // Infinity in these sizes crashes the app. WinUI refuses it or handles it everywhere else, and MaxWidth/MaxHeight need it.
    // WinUI stores sizes as float, so 1e39 becomes infinity there.
    inline bool CrashingInfinity(const std::wstring& property, const std::wstring& value)
    {
        if (property != L"MinWidth" && property != L"MinHeight" &&
            property != L"ItemWidth" && property != L"ItemHeight" && property != L"OpenPaneLength") return false;
        double number = 0.0;
        return ParseNumber(value, &number) && std::isinf(static_cast<float>(number));
    }

    inline std::wstring InvalidValueMessage(const std::wstring& property, const std::wstring& type,
                                            const std::wstring& value, const std::wstring& reason)
    {
        return L"Cannot set property '" + property + L"' to '" + value + L"' (type " +
            (type.empty() ? L"unspecified" : type) + L"): " + reason;
    }

    template<typename Convert, typename Set>
    HRESULT WriteLiteral(const std::wstring& property, const std::wstring& type, const std::wstring& value,
                         Convert convert, Set set, std::wstring* error)
    {
        if (error) error->clear();
        auto fail = [&](HRESULT hr, const wchar_t* reason, bool invalid) {
            wchar_t hex[16]{};
            swprintf_s(hex, L"0x%08X", static_cast<unsigned int>(hr));
            if (error) *error = (invalid ? L"invalid-value|" : L"property-write-failed|") +
                InvalidValueMessage(property, type, value, std::wstring(reason) + L" (" + hex + L")");
            return hr;
        };
        const bool numberType = type == L"Double" || type == L"System.Double" || type == L"Windows.Foundation.Double" ||
            type == L"Single" || type == L"Windows.Foundation.Single";
        if (numberType && NegativeDimension(property, value))
            return fail(E_INVALIDARG, L"out of range; dimensions must be nonnegative (Width/Height also accept Auto)", true);
        if (numberType && CrashingInfinity(property, value))
            return fail(E_INVALIDARG, L"must be a finite number of 0 or more", true);
        const HRESULT converted = convert();
        if (FAILED(converted))
            return fail(converted, L"conversion to the requested XAML type failed", converted != E_OUTOFMEMORY);
        const HRESULT written = set();
        if (FAILED(written))
            return fail(written, L"the property setter rejected the value; check its allowed range", written == E_INVALIDARG);
        return written;
    }
}
