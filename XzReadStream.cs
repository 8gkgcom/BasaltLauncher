using System;
using System.IO;
using System.Runtime.InteropServices;

// Stream an embedded XZ file into TarReader without materializing the whole
// decompressed GPU library. The native decoder is part of the .NET bundle.
internal sealed class XzReadStream : Stream
{
    const string Library = "liblzma-5.dll";
    const int Run = 0, Finish = 3, Ok = 0, StreamEnd = 1;
    const ulong MemoryLimit = 96UL * 1024 * 1024;

    // lzma_stream, including the reserved tail in liblzma 5.x's public API.
    [StructLayout(LayoutKind.Sequential)]
    struct State
    {
        public IntPtr Input;
        public nuint AvailableIn;
        public ulong TotalIn;
        public IntPtr Output;
        public nuint AvailableOut;
        public ulong TotalOut;
        public IntPtr Allocator, Internal, Reserved1, Reserved2, Reserved3, Reserved4;
        public ulong SeekPosition, ReservedInt2;
        public nuint ReservedInt3, ReservedInt4;
        public int ReservedEnum1, ReservedEnum2;
    }

    [DllImport(Library, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern int lzma_stream_decoder(ref State stream, ulong limit, uint flags);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern int lzma_code(ref State stream, int action);
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern void lzma_end(ref State stream);

    readonly Stream source;
    readonly byte[] buffer = new byte[128 * 1024];
    State state;
    int offset, remaining;
    bool atEnd, complete, disposed;

    // Source lifetime belongs to the caller.
    internal XzReadStream(Stream source)
    {
        this.source = source;
        int result = lzma_stream_decoder(ref state, MemoryLimit, 0);
        if (result != Ok) throw new InvalidDataException("无法初始化内置 XZ 解压器，错误码 " + result);
    }

    public override unsafe int Read(Span<byte> destination)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (destination.IsEmpty || complete) return 0;
        for (;;) {
            if (remaining == 0 && !atEnd) {
                offset = 0;
                remaining = source.Read(buffer, 0, buffer.Length);
                atEnd = remaining == 0;
            }
            int result;
            fixed (byte* input = buffer, output = destination) {
                state.Input = (IntPtr)(input + offset);
                state.AvailableIn = (nuint)remaining;
                state.Output = (IntPtr)output;
                state.AvailableOut = (nuint)destination.Length;
                result = lzma_code(ref state, atEnd ? Finish : Run);
                state.Input = state.Output = IntPtr.Zero;
            }
            if (result != Ok && result != StreamEnd)
                throw new InvalidDataException("内置组件的 XZ 数据无效，错误码 " + result);
            int consumed = remaining - checked((int)state.AvailableIn);
            offset += consumed;
            remaining -= consumed;
            int written = destination.Length - checked((int)state.AvailableOut);
            if (result == StreamEnd) {
                if (remaining != 0 || source.ReadByte() != -1)
                    throw new InvalidDataException("内置组件有多余数据。");
                complete = true;
            }
            if (written != 0 || complete) return written;
            if (consumed == 0) throw new EndOfStreamException("内置组件的 XZ 数据不完整。");
        }
    }

    public override int Read(byte[] bytes, int index, int count) => Read(bytes.AsSpan(index, count));
    protected override void Dispose(bool disposing)
    {
        if (!disposed) {
            disposed = true;
            lzma_end(ref state);
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => !disposed;
    public override bool CanWrite => false;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => (long)state.TotalOut; set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
