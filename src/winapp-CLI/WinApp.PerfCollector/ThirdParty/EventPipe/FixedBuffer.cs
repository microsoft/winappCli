#nullable disable

using System;
using System.Buffers;
using System.Runtime.InteropServices;

namespace Microsoft.Diagnostics.Tracing.EventPipe
{
    internal sealed class FixedBuffer : MemoryManager<byte>
    {
        internal const int MaximumLength = 64 * 1024 * 1024;
        private IntPtr _pointer;
        private int _length;

        internal FixedBuffer(int length)
        {
            if (length < 0 || length > MaximumLength)
                throw new FormatException("Invalid or oversized EventPipe buffer length.");
            _pointer = Marshal.AllocHGlobal(length);
            _length = length;
        }

        protected override void Dispose(bool disposing)
        {
            Marshal.FreeHGlobal(_pointer);
            _pointer = IntPtr.Zero;
            _length = 0;
        }

        public unsafe override Span<byte> GetSpan()
        {
            return new Span<byte>(_pointer.ToPointer(), _length);
        }

        public override MemoryHandle Pin(int elementIndex = 0)
        {
            throw new NotSupportedException();
        }

        public override void Unpin()
        {
        }
    }
}
