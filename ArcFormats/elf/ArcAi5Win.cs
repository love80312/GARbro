//! \file       ArcAi5Win.cs
//! \date       Mon Jun 29 04:41:29 2015
//! \brief      Ai5Win engine resource archive.
//
// Copyright (C) 2015-2018 by morkt
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to
// deal in the Software without restriction, including without limitation the
// rights to use, copy, modify, merge, publish, distribute, sublicense, and/or
// sell copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING
// FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS
// IN THE SOFTWARE.
//

using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using GameRes.Compression;
using GameRes.Utility;

namespace GameRes.Formats.Elf
{
    [Serializable]
    public class ArcIndexScheme
    {
        public int  NameLength;
        public byte NameKey;
        public uint SizeKey;
        public uint OffsetKey;
    }

    [Serializable]
    public class Ai5Scheme : ResourceScheme
    {
        public Dictionary<string, ArcIndexScheme> KnownSchemes;
    }

    [Export(typeof(ArchiveFormat))]
    [ExportMetadata("Priority", -1)]
    public class ArcAI5Opener : ArchiveFormat
    {
        public override string         Tag { get { return "ARC/AI5WIN"; } }
        public override string Description { get { return "AI5WIN engine resource archive"; } }
        public override uint     Signature { get { return 0; } }
        public override bool  IsHierarchic { get { return false; } }
        public override bool      CanWrite { get { return false; } }

        static Ai5Scheme DefaultScheme = new Ai5Scheme { KnownSchemes = new Dictionary<string, ArcIndexScheme>() };
        public Dictionary<string, ArcIndexScheme> KnownSchemes { get { return DefaultScheme.KnownSchemes; } }

        public override ResourceScheme Scheme
        {
            get { return DefaultScheme; }
            set { DefaultScheme = (Ai5Scheme)value; }
        }

        public override ArcFile TryOpen (ArcView file)
        {
            if (0 == KnownSchemes.Count)
                return null;
            int count = file.View.ReadInt32 (0);
            if (!IsSaneCount (count))
                return null;
            var reader = new Ai5ArcIndexReader (file, count);
            var dir = reader.TrySchemes (KnownSchemes.Values);
            if (null == dir)
                dir = reader.TrySchemes (reader.GuessSchemes());
            if (null == dir)
                return null;
            return new ArcFile (file, this, dir);
        }

        public override Stream OpenEntry (ArcFile arc, Entry entry)
        {
            var input = arc.File.CreateStream (entry.Offset, entry.Size);
            if (entry.Name.HasAnyOfExtensions ("mes", "lib", "a", "a6", "msk", "x"))
                return new LzssStream (input);
            return input;
        }
    }

    internal class Ai5ArcIndexReader
    {
        protected ArcView       m_file;
        protected int           m_count;
        protected List<Entry>   m_dir;
        protected byte[]        m_name_buf = new byte[0x100];

        public Ai5ArcIndexReader (ArcView file, int count)
        {
            m_file = file;
            m_count = count;
            m_dir = new List<Entry> (m_count);
        }

        public List<Entry> TrySchemes (IEnumerable<ArcIndexScheme> schemes)
        {
            foreach (var scheme in schemes)
            {
                try
                {
                    var dir = Read (scheme);
                    if (dir != null)
                        return dir;
                }
                catch { /* ignore parse errors */ }
            }
            return null;
        }

        public List<Entry> Read (ArcIndexScheme scheme)
        {
            if (scheme.NameLength > m_name_buf.Length)
                m_name_buf = new byte[scheme.NameLength];
            m_dir.Clear();
            int  index_offset = 4;
            uint index_size = (uint)(m_count * (scheme.NameLength + 8));
            if (index_size > m_file.View.Reserve (index_offset, index_size))
                return null;
            for (int i = 0; i < m_count; ++i)
            {
                m_file.View.Read (index_offset, m_name_buf, 0, (uint)scheme.NameLength);
                string name = DecryptName (scheme);
                if (string.IsNullOrWhiteSpace (name))
                    return null;
                index_offset += scheme.NameLength;
                var entry = FormatCatalog.Instance.Create<Entry> (name);
                entry.Size   = m_file.View.ReadUInt32 (index_offset)   ^ scheme.SizeKey;
                entry.Offset = m_file.View.ReadUInt32 (index_offset+4) ^ scheme.OffsetKey;
                if (entry.Offset < index_size+4 || !entry.CheckPlacement (m_file.MaxOffset))
                    return null;
                m_dir.Add (entry);
                index_offset += 8;
            }
            return m_dir;
        }

        internal string DecryptName (ArcIndexScheme scheme)
        {
            int n;
            for (n = 0; n < m_name_buf.Length; ++n)
            {
                if (n > scheme.NameLength)
                    return null;
                m_name_buf[n] ^= scheme.NameKey;
                if (0 == m_name_buf[n])
                    break;
                if (m_name_buf[n] < 0x20)
                    return null;
            }
            if (n != 0)
                return Encodings.cp932.GetString (m_name_buf, 0, n);
            else
                return null;
        }

        internal IEnumerable<ArcIndexScheme> GuessSchemes ()
        {
            if (m_count < 2)
                yield break;
            foreach (int name_length in NameLengths)
            {
                uint data_offset = (uint)((name_length + 8) * m_count + 4);
                byte name_key = m_file.View.ReadByte (3 + name_length);
                uint first_size   = m_file.View.ReadUInt32 (4 + name_length);
                uint first_offset = m_file.View.ReadUInt32 (8 + name_length);
                uint offset_key = data_offset ^ first_offset;
                uint second_offset = m_file.View.ReadUInt32 ((name_length+8) * 2) ^ offset_key;
                if (second_offset < data_offset || second_offset >= m_file.MaxOffset)
                    continue;
                uint size_key = (second_offset - data_offset) ^ first_size;
                if (0 == offset_key || 0 == size_key)
                    continue;
                yield return new ArcIndexScheme {
                    NameLength = name_length,
                    NameKey = name_key,
                    SizeKey = size_key,
                    OffsetKey = offset_key,
                };
            }
        }

        static readonly int[] NameLengths = { 0x14, 0x1E, 0x20, 0x100 };
    }

    /// <summary>
    /// AI6WIN uses a different ARC index layout from AI5WIN. Keep this opener
    /// independent of ArcAI5Opener so the existing AI5 scheme detection stays
    /// unchanged.
    /// </summary>
    [Export(typeof(ArchiveFormat))]
    public class ArcAI6Opener : ArchiveFormat
    {
        const int NameFieldSize = 260;
        const int RecordSize = NameFieldSize + 12;

        public override string Tag { get { return "ARC/AI6WIN"; } }
        public override string Description { get { return "AI6WIN engine resource archive"; } }
        public override uint Signature { get { return 0; } }
        public override bool IsHierarchic { get { return true; } }
        public override bool CanWrite { get { return false; } }

        public ArcAI6Opener ()
        {
            // AI6WIN archives conventionally use .arc. Signature is zero, so
            // TryOpen performs strict structural validation before accepting it.
            Extensions = new string[] { "arc" };
        }

        public override ArcFile TryOpen (ArcView file)
        {
            if (file.MaxOffset < 4)
                return null;

            // AI6WIN's entry count is a little-endian 32-bit integer.
            int count = file.View.ReadInt32 (0);
            if (!IsSaneCount (count))
                return null;

            uint indexSize = (uint)count * RecordSize;
            if (indexSize > file.View.Reserve (4, indexSize))
                return null;

            long dataOffset = 4L + indexSize;
            var reader = new Ai6WinArcIndexReader (file, count, dataOffset);
            var dir = reader.Read();
            if (null == dir)
                return null;
            return new ArcFile (file, this, dir);
        }

        public override Stream OpenEntry (ArcFile arc, Entry entry)
        {
            var packed = entry as PackedEntry;
            if (null == packed || !packed.IsPacked)
                return base.OpenEntry (arc, entry);

            var input = arc.File.CreateStream (entry.Offset, entry.Size, entry.Name);
            try
            {
                // The AI6WIN LZSS parameters match GARbro's default LzssStream:
                // 0x1000-byte frame, zero fill, initial frame position 0xFEE,
                // LSB-first control flags, and match length 3..18.
                var decoder = new LzssStream (input);
                return new Ai6WinLimitedStream (decoder, packed.UnpackedSize);
            }
            catch
            {
                input.Dispose();
                throw;
            }
        }
    }

    internal sealed class Ai6WinArcIndexReader
    {
        readonly ArcView m_file;
        readonly int m_count;
        readonly long m_data_offset;
        readonly List<Entry> m_dir;
        readonly byte[] m_record = new byte[NameFieldSize + 12];

        const int NameFieldSize = 260;
        const int RecordSize = NameFieldSize + 12;

        public Ai6WinArcIndexReader (ArcView file, int count, long dataOffset)
        {
            m_file = file;
            m_count = count;
            m_data_offset = dataOffset;
            m_dir = new List<Entry> (count);
        }

        public List<Entry> Read ()
        {
            uint indexOffset = 4;
            for (int i = 0; i < m_count; ++i)
            {
                m_file.View.Read (indexOffset, m_record, 0, RecordSize);

                string name = DecryptName (m_record);
                if (null == name)
                    return null;

                uint packedSize = ReadUInt32BE (m_record, NameFieldSize);
                uint unpackedSize = ReadUInt32BE (m_record, NameFieldSize + 4);
                uint offset = ReadUInt32BE (m_record, NameFieldSize + 8);

                // GARbro's seekable-entry helpers use Int32 capacities. Reject
                // impossible sizes and every offset/size range outside the ARC.
                if (unpackedSize > int.MaxValue)
                    return null;
                if ((packedSize == 0 && unpackedSize != 0) ||
                    (packedSize != unpackedSize && unpackedSize == 0))
                    return null;
                if (offset < m_data_offset || offset > m_file.MaxOffset ||
                    packedSize > m_file.MaxOffset - offset)
                    return null;

                var entry = FormatCatalog.Instance.Create<PackedEntry> (name);
                entry.Offset = offset;
                entry.Size = packedSize;
                entry.UnpackedSize = unpackedSize;
                // The AI6WIN reference implementation uses size inequality as
                // its compression flag; equal sizes are stored verbatim.
                entry.IsPacked = packedSize != unpackedSize;
                m_dir.Add (entry);

                indexOffset += RecordSize;
            }
            return m_dir;
        }

        static string DecryptName (byte[] record)
        {
            int length = NameFieldSize;
            while (length > 0 && 0 == record[length - 1])
                --length;
            if (0 == length)
                return null;

            var nameBytes = new byte[length];
            for (int i = 0; i < length; ++i)
            {
                // The last encoded byte is adjusted by 2, the preceding one
                // by 3, and so on. Arithmetic intentionally wraps at 8 bits.
                int key = length - i + 1;
                int decoded = record[i] - key;
                if (decoded < 0)
                    return null;
                nameBytes[i] = (byte)decoded;
            }

            string name = Encodings.cp932.GetString (nameBytes);
            if (string.IsNullOrWhiteSpace (name) || name.IndexOf ('\0') >= 0)
                return null;

            name = name.Replace ('\\', '/');
            if (!ArchiveFormat.IsValidEntryName (name) || name.StartsWith ("/", StringComparison.Ordinal))
                return null;

            // Do not accept paths that could escape the extraction directory.
            string[] components = name.Split ('/');
            foreach (string component in components)
            {
                if ("." == component || ".." == component || component.Length == 0)
                    return null;
            }
            if (components[0].EndsWith (":", StringComparison.Ordinal))
                return null;
            return name;
        }

        static uint ReadUInt32BE (byte[] data, int offset)
        {
            return ((uint)data[offset] << 24) |
                   ((uint)data[offset + 1] << 16) |
                   ((uint)data[offset + 2] << 8) |
                    (uint)data[offset + 3];
        }
    }

    /// <summary>
    /// Bounds decompression to the uncompressed size recorded in the AI6WIN
    /// directory and reports truncated streams instead of silently exporting
    /// incomplete data.
    /// </summary>
    internal sealed class Ai6WinLimitedStream : Stream
    {
        readonly Stream m_input;
        readonly long m_length;
        long m_remaining;
        bool m_disposed;

        public Ai6WinLimitedStream (Stream input, uint length)
        {
            m_input = input;
            m_length = length;
            m_remaining = length;
        }

        public override bool CanRead { get { return !m_disposed && m_input.CanRead; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return m_length; } }
        public override long Position
        {
            get { return m_length - m_remaining; }
            set { throw new NotSupportedException(); }
        }

        public override int Read (byte[] buffer, int offset, int count)
        {
            if (m_disposed)
                throw new ObjectDisposedException (GetType().FullName);
            if (null == buffer)
                throw new ArgumentNullException ("buffer");
            if (offset < 0 || count < 0 || buffer.Length - offset < count)
                throw new ArgumentOutOfRangeException();
            if (0 == count)
                return 0;
            if (0 == m_remaining)
            {
                ValidateEnd();
                return 0;
            }

            int requested = (int)Math.Min ((long)count, m_remaining);
            int read = m_input.Read (buffer, offset, requested);
            if (read <= 0)
                throw new InvalidDataException ("AI6WIN LZSS data ended before the declared unpacked size.");
            m_remaining -= read;
            if (0 == m_remaining)
                ValidateEnd();
            return read;
        }

        void ValidateEnd ()
        {
            // The reference tool checks the fully decompressed length. Probe
            // once beyond the declared size so malformed streams cannot be
            // silently truncated to a seemingly valid result.
            if (-1 != m_input.ReadByte())
                throw new InvalidDataException ("AI6WIN LZSS data exceeds the declared unpacked size.");
        }

        public override void Flush ()
        {
        }

        public override long Seek (long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength (long value)
        {
            throw new NotSupportedException();
        }

        public override void Write (byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose (bool disposing)
        {
            if (!m_disposed)
            {
                if (disposing)
                    m_input.Dispose();
                m_disposed = true;
            }
            base.Dispose (disposing);
        }
    }

    /// <summary>
    /// Silky Engine AI6WIN archives use a variable-length index. This is
    /// distinct from the fixed 260-byte-name ARC variant handled above.
    /// The first DWORD is the byte length of the index (excluding this DWORD).
    /// </summary>
    [Export(typeof(ArchiveFormat))]
    [ExportMetadata("Priority", 10)]
    public class ArcSilkyAI6Opener : ArchiveFormat
    {
        public override string Tag { get { return "ARC/AI6WIN-SILKY"; } }
        public override string Description { get { return "Silky Engine AI6WIN variable-length LZSS archive"; } }
        public override uint Signature { get { return 0; } }
        public override bool IsHierarchic { get { return true; } }
        public override bool CanWrite { get { return false; } }

        public ArcSilkyAI6Opener ()
        {
            Extensions = new string[] { "arc" };
        }

        public override ArcFile TryOpen (ArcView file)
        {
            if (file.MaxOffset < 4)
                return null;

            // The first DWORD is the size of the variable-length index only.
            // The first payload byte therefore starts at 4 + indexSize.
            uint indexSize = ReadUInt32LE (file, 0);
            if (indexSize < 14 || indexSize > file.MaxOffset - 4)
                return null;

            long indexEnd = 4L + indexSize;
            var reader = new SilkyAI6ArcIndexReader (file, indexEnd);
            var dir = reader.Read();
            if (null == dir || 0 == dir.Count)
                return null;
            return new ArcFile (file, this, dir);
        }

        public override Stream OpenEntry (ArcFile arc, Entry entry)
        {
            var packed = entry as PackedEntry;
            if (null == packed || !packed.IsPacked)
                return base.OpenEntry (arc, entry);

            var input = arc.File.CreateStream (entry.Offset, entry.Size, entry.Name);
            try
            {
                // SilkyLZSS uses the same 4 KiB ring buffer, zero fill,
                // initial position 0xFEE, LSB-first flags and 3..18 matches
                // as GARbro's existing LzssStream implementation.
                var decoder = new LzssStream (input);
                return new Ai6WinLimitedStream (decoder, packed.UnpackedSize);
            }
            catch
            {
                input.Dispose();
                throw;
            }
        }

        static uint ReadUInt32LE (ArcView file, long offset)
        {
            byte[] data = file.View.ReadBytes (offset, 4);
            if (data.Length != 4)
                throw new InvalidDataException ("Incomplete Silky AI6WIN ARC header.");
            return (uint)data[0] | ((uint)data[1] << 8) |
                   ((uint)data[2] << 16) | ((uint)data[3] << 24);
        }
    }

    internal sealed class SilkyAI6ArcIndexReader
    {
        readonly ArcView m_file;
        readonly long m_index_end;
        readonly List<Entry> m_dir = new List<Entry>();
        static readonly System.Text.Encoding NameEncoding = Encodings.cp932.WithFatalFallback();

        public SilkyAI6ArcIndexReader (ArcView file, long indexEnd)
        {
            m_file = file;
            m_index_end = indexEnd;
        }

        public List<Entry> Read ()
        {
            long indexOffset = 4;
            while (indexOffset < m_index_end)
            {
                // Each record: 1-byte encoded-name length, name bytes,
                // compressed size, unpacked size and absolute data offset.
                // The three DWORD values are big-endian.
                if (m_index_end - indexOffset < 14)
                    return null;

                int nameLength = m_file.View.ReadByte (indexOffset++);
                if (0 == nameLength || m_index_end - indexOffset < nameLength + 12)
                    return null;

                byte[] encodedName = new byte[nameLength];
                if (m_file.View.Read (indexOffset, encodedName, 0, (uint)nameLength) != nameLength)
                    return null;
                indexOffset += nameLength;

                string name = DecryptName (encodedName);
                if (null == name)
                    return null;

                uint packedSize = ReadUInt32BE (indexOffset);
                uint unpackedSize = ReadUInt32BE (indexOffset + 4);
                uint dataOffset = ReadUInt32BE (indexOffset + 8);
                indexOffset += 12;

                if (unpackedSize > int.MaxValue)
                    return null;
                if ((0 == packedSize && 0 != unpackedSize) ||
                    (packedSize != unpackedSize && 0 == unpackedSize))
                    return null;
                if (dataOffset < m_index_end || dataOffset > m_file.MaxOffset ||
                    packedSize > m_file.MaxOffset - dataOffset)
                    return null;

                var entry = FormatCatalog.Instance.Create<PackedEntry> (name);
                entry.Offset = dataOffset;
                entry.Size = packedSize;
                entry.UnpackedSize = unpackedSize;
                // The reference SilkyArc reader decompresses only when the
                // stored and unpacked sizes differ; equal sizes are raw data.
                entry.IsPacked = packedSize != unpackedSize;
                m_dir.Add (entry);
            }

            // The index must end exactly on a complete record boundary.
            return indexOffset == m_index_end ? m_dir : null;
        }

        static string DecryptName (byte[] encoded)
        {
            var decoded = new byte[encoded.Length];
            for (int i = encoded.Length - 1; i >= 0; --i)
            {
                // SilkyArc decrypts from right to left, adding 1, 2, 3...
                // with unsigned-byte wraparound.
                decoded[i] = unchecked((byte)(encoded[i] + encoded.Length - i));
            }

            string name;
            try
            {
                name = NameEncoding.GetString (decoded);
            }
            catch (System.Text.DecoderFallbackException)
            {
                return null;
            }
            if (string.IsNullOrWhiteSpace (name) || name.IndexOf ('\0') >= 0)
                return null;

            name = name.Replace ('\\', '/');
            if (!ArchiveFormat.IsValidEntryName (name) || name.StartsWith ("/", StringComparison.Ordinal))
                return null;

            // Reject absolute paths, drive prefixes and traversal segments.
            string[] components = name.Split ('/');
            foreach (string component in components)
            {
                if (0 == component.Length || "." == component || ".." == component)
                    return null;
            }
            if (components[0].IndexOf (':') >= 0)
                return null;
            foreach (char c in name)
            {
                if (char.IsControl (c))
                    return null;
            }
            return name;
        }

        uint ReadUInt32BE (long offset)
        {
            byte[] data = m_file.View.ReadBytes (offset, 4);
            if (data.Length != 4)
                throw new InvalidDataException ("Incomplete Silky AI6WIN ARC index.");
            return ((uint)data[0] << 24) | ((uint)data[1] << 16) |
                   ((uint)data[2] << 8) | data[3];
        }
    }

}
