// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using Microsoft.Diagnostics.Tracing.EventPipe;

namespace Microsoft.Diagnostics.Tracing;

internal sealed record EventPipeMetadata(int MetaDataId, string ProviderName, int EventId, string EventName, int? Version)
{
    public static EventPipeMetadata ReadV5OrLower(ref SpanReader reader, int pointerSize, int processId, int version)
    {
        var id = reader.ReadInt32();
        var provider = reader.ReadNullTerminatedUTF16String();
        var eventId = reader.ReadInt32();
        var name = reader.ReadNullTerminatedUTF16String();
        reader.ReadUInt64(); // Keywords.
        var eventVersion = reader.ReadInt32();
        reader.ReadInt32(); // Level.
        reader.ReadBytes(reader.RemainingBytes.Length);
        return new(id, provider, eventId, name, eventVersion);
    }

    public static EventPipeMetadata ReadV6OrGreater(ref SpanReader reader, int pointerSize)
    {
        var metadata = reader.CreateChildReader(reader.ReadUInt16());
        var id = checked((int)metadata.ReadVarUInt32());
        var provider = metadata.ReadVarUIntUTF8String();
        var eventId = checked((int)metadata.ReadVarUInt32());
        var name = metadata.ReadVarUIntUTF8String();
        // Fields are length-prefixed. Skip them without constructing a payload schema.
        var fields = metadata.ReadUInt16();
        for (var i = 0; i < fields; i++)
        {
            metadata.ReadBytes(metadata.ReadUInt16());
        }
        var optional = metadata.CreateChildReader(metadata.ReadUInt16());
        int? version = 0;
        while (!optional.RemainingBytes.IsEmpty)
        {
            switch (optional.ReadUInt8())
            {
                case 1: // Opcode.
                case 8: // Level.
                    optional.ReadUInt8();
                    break;
                case 3: // Keywords.
                    optional.ReadUInt64();
                    break;
                case 4: // Message.
                case 5: // Description.
                    optional.ReadVarUIntUTF8String();
                    break;
                case 6: // Key/value.
                    optional.ReadVarUIntUTF8String();
                    optional.ReadVarUIntUTF8String();
                    break;
                case 7: // Provider GUID.
                    optional.ReadBytes(16);
                    break;
                case 9:
                    version = optional.ReadUInt8();
                    break;
                default:
                    // Unknown optional metadata has no individual length prefix.
                    // Do not guess the CLR payload version that follows it.
                    return new(id, provider, eventId, name, null);
            }
        }
        return new(id, provider, eventId, name, version);
    }
}
