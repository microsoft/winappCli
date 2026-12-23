// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#pragma once

#include <intrin.h>

#include <cstdint>
#include <cstring>
#include <string>

// The C# compiler's hash of a source file's text, as uppercase hex: XXH3-128 (seed 0) of its UTF-16 characters without the
// byte order mark. It writes this hash into each [InterceptsLocation] attribute
// (https://github.com/dotnet/roslyn/blob/main/docs/features/interceptors.md), so it says which source a module runs.
// Empty for 120 characters or fewer, which XXH3 hashes differently and no component's file is as short as.
inline std::wstring DevToolsContentHash(const std::wstring& text)
{
    static constexpr unsigned char kSecret[192] = {
        0xb8, 0xfe, 0x6c, 0x39, 0x23, 0xa4, 0x4b, 0xbe, 0x7c, 0x01, 0x81, 0x2c, 0xf7, 0x21, 0xad, 0x1c,
        0xde, 0xd4, 0x6d, 0xe9, 0x83, 0x90, 0x97, 0xdb, 0x72, 0x40, 0xa4, 0xa4, 0xb7, 0xb3, 0x67, 0x1f,
        0xcb, 0x79, 0xe6, 0x4e, 0xcc, 0xc0, 0xe5, 0x78, 0x82, 0x5a, 0xd0, 0x7d, 0xcc, 0xff, 0x72, 0x21,
        0xb8, 0x08, 0x46, 0x74, 0xf7, 0x43, 0x24, 0x8e, 0xe0, 0x35, 0x90, 0xe6, 0x81, 0x3a, 0x26, 0x4c,
        0x3c, 0x28, 0x52, 0xbb, 0x91, 0xc3, 0x00, 0xcb, 0x88, 0xd0, 0x65, 0x8b, 0x1b, 0x53, 0x2e, 0xa3,
        0x71, 0x64, 0x48, 0x97, 0xa2, 0x0d, 0xf9, 0x4e, 0x38, 0x19, 0xef, 0x46, 0xa9, 0xde, 0xac, 0xd8,
        0xa8, 0xfa, 0x76, 0x3f, 0xe3, 0x9c, 0x34, 0x3f, 0xf9, 0xdc, 0xbb, 0xc7, 0xc7, 0x0b, 0x4f, 0x1d,
        0x8a, 0x51, 0xe0, 0x4b, 0xcd, 0xb4, 0x59, 0x31, 0xc8, 0x9f, 0x7e, 0xc9, 0xd9, 0x78, 0x73, 0x64,
        0xea, 0xc5, 0xac, 0x83, 0x34, 0xd3, 0xeb, 0xc3, 0xc5, 0x81, 0xa0, 0xff, 0xfa, 0x13, 0x63, 0xeb,
        0x17, 0x0d, 0xdd, 0x51, 0xb7, 0xf0, 0xda, 0x49, 0xd3, 0x16, 0x55, 0x26, 0x29, 0xd4, 0x68, 0x9e,
        0x2b, 0x16, 0xbe, 0x58, 0x7d, 0x47, 0xa1, 0xfc, 0x8f, 0xf8, 0xb8, 0xd1, 0x7a, 0xd0, 0x31, 0xce,
        0x45, 0xcb, 0x3a, 0x8f, 0x95, 0x16, 0x04, 0x28, 0xaf, 0xd7, 0xfb, 0xca, 0xbb, 0x4b, 0x40, 0x7e,
    };
    constexpr uint64_t kPrime32_1 = 0x9E3779B1u, kPrime32_2 = 0x85EBCA77u, kPrime32_3 = 0xC2B2AE3Du;
    constexpr uint64_t kPrime64_1 = 0x9E3779B185EBCA87u, kPrime64_2 = 0xC2B2AE3D27D4EB4Fu, kPrime64_3 = 0x165667B19E3779F9u,
                       kPrime64_4 = 0x85EBCA77C2B2AE63u, kPrime64_5 = 0x27D4EB2F165667C5u;
    constexpr size_t kStripe = 64, kStripesPerBlock = (sizeof(kSecret) - kStripe) / 8, kBlock = kStripe * kStripesPerBlock;

    const auto* input = reinterpret_cast<const unsigned char*>(text.data());
    const size_t length = text.size() * sizeof(wchar_t);
    if (length <= 240) return {};
    auto read = [](const unsigned char* at) { uint64_t value; std::memcpy(&value, at, sizeof(value)); return value; };

    uint64_t acc[8] = { kPrime32_3, kPrime64_1, kPrime64_2, kPrime64_3, kPrime64_4, kPrime32_2, kPrime64_5, kPrime32_1 };
    auto accumulate = [&](const unsigned char* stripe, const unsigned char* secret) {
        for (size_t i = 0; i < 8; ++i) {
            const uint64_t value = read(stripe + i * 8), key = value ^ read(secret + i * 8);
            acc[i ^ 1] += value;
            acc[i] += (key & 0xFFFFFFFFu) * (key >> 32);
        }
    };
    const size_t blocks = (length - 1) / kBlock;
    for (size_t block = 0; block <= blocks; ++block) {
        const size_t stripes = block < blocks ? kStripesPerBlock : ((length - 1) - kBlock * blocks) / kStripe;
        for (size_t i = 0; i < stripes; ++i) accumulate(input + block * kBlock + i * kStripe, kSecret + i * 8);
        if (block == blocks) break;
        for (size_t i = 0; i < 8; ++i)
            acc[i] = (acc[i] ^ (acc[i] >> 47) ^ read(kSecret + sizeof(kSecret) - kStripe + i * 8)) * kPrime32_1;
    }
    accumulate(input + length - kStripe, kSecret + sizeof(kSecret) - kStripe - 7);

    auto merge = [&](const unsigned char* secret, uint64_t result) {
        for (size_t i = 0; i < 4; ++i) {
            const uint64_t a = acc[2 * i] ^ read(secret + 16 * i), b = acc[2 * i + 1] ^ read(secret + 16 * i + 8);
#if defined(_M_ARM64)
            result += (a * b) ^ __umulh(a, b);
#else
            uint64_t high = 0;
            const uint64_t low = _umul128(a, b, &high);
            result += low ^ high;
#endif
        }
        result = (result ^ (result >> 37)) * 0x165667919E3779F9u;
        return result ^ (result >> 32);
    };
    const uint64_t halves[] = { merge(kSecret + sizeof(kSecret) - kStripe - 11, ~(length * kPrime64_2)),
                                merge(kSecret + 11, length * kPrime64_1) };
    std::wstring hex;
    for (const uint64_t half : halves)
        for (int shift = 60; shift >= 0; shift -= 4) hex += L"0123456789ABCDEF"[(half >> shift) & 15];
    return hex;
}
