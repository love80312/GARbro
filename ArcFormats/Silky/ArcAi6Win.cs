//! \file       ArcAi6Win.cs
//! \brief      AI6WIN and Silky variable-index archives, plus Silky MES scripts.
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
//
// This file follows GARbro's existing ArchiveFormat / ScriptFormat extension
// points.  The fixed-width AI6WIN index and variable-width Silky index remain
// separate formats because their headers and name encodings are different.

using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using GameRes;
using GameRes.Compression;
using GameRes.Utility;
using GameRes.Formats.Strings;

namespace GameRes.Formats.Silky
{
    [Export(typeof(ArchiveFormat))]
    public class Ai6Opener : ArchiveFormat
    {
        const int NameFieldSize = 260;
        const int RecordSize = NameFieldSize + 12;

        public override string Tag { get { return "ARC/AI6WIN"; } }
        public override string Description { get { return "AI6WIN engine resource archive"; } }
        public override uint Signature { get { return 0; } }
        public override bool IsHierarchic { get { return true; } }
        public override bool CanWrite { get { return true; } }

        public Ai6Opener ()
        {
            Extensions = new[] { "arc" };
        }

        public override ArcFile TryOpen (ArcView file)
        {
            if (file.MaxOffset < 4)
                return null;

            int count = file.View.ReadInt32 (0);
            if (!IsSaneCount (count))
                return null;

            long indexEnd = 4L + (long)count * RecordSize;
            if (indexEnd > file.MaxOffset)
                return null;

            var dir = new List<Entry> (count);
            var record = new byte[RecordSize];
            long indexOffset = 4;
            for (int i = 0; i < count; ++i)
            {
                if (file.View.Read (indexOffset, record, 0, RecordSize) != RecordSize)
                    return null;

                string name = SilkyArchiveValidation.DecodeFixedName (record, NameFieldSize);
                if (null == name)
                    return null;

                uint packedSize = SilkyArchiveValidation.ReadUInt32BE (record, NameFieldSize);
                uint unpackedSize = SilkyArchiveValidation.ReadUInt32BE (record, NameFieldSize + 4);
                uint dataOffset = SilkyArchiveValidation.ReadUInt32BE (record, NameFieldSize + 8);
                if (!SilkyArchiveValidation.IsValidEntryRange (file, indexEnd, dataOffset, packedSize, unpackedSize))
                    return null;

                var entry = FormatCatalog.Instance.Create<PackedEntry> (name);
                entry.Offset = dataOffset;
                entry.Size = packedSize;
                entry.UnpackedSize = unpackedSize;
                entry.IsPacked = packedSize != unpackedSize;
                dir.Add (entry);
                indexOffset += RecordSize;
            }
            if (!SilkyArchiveValidation.ValidateDirectory (dir))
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
                return new SilkyLimitedStream (new LzssStream (input), packed.UnpackedSize);
            }
            catch
            {
                input.Dispose();
                throw;
            }
        }

        public override void Create (Stream output, IEnumerable<Entry> list, ResourceOptions options, EntryCallback callback)
        {
            SilkyAi6ArcWriter.Create (output, list, false, callback);
        }
    }

    /// <summary>
    /// Silky AI6WIN ARC variant.  Unlike ARC/AI6WIN, its first DWORD is the
    /// byte length of a variable-size index, not the number of members.
    /// </summary>
    [Export(typeof(ArchiveFormat))]
    [ExportMetadata ("Priority", 10)]
    public class SilkyAi6Opener : ArchiveFormat
    {
        public override string Tag { get { return "ARC/AI6WIN-SILKY"; } }
        public override string Description { get { return "Silky Engine AI6WIN variable-index archive"; } }
        public override uint Signature { get { return 0; } }
        public override bool IsHierarchic { get { return true; } }
        public override bool CanWrite { get { return true; } }

        public SilkyAi6Opener ()
        {
            Extensions = new[] { "arc" };
        }

        public override ArcFile TryOpen (ArcView file)
        {
            if (file.MaxOffset < 4)
                return null;

            uint indexSize = SilkyArchiveValidation.ReadUInt32LE (file, 0);
            if (indexSize < 14 || indexSize > file.MaxOffset - 4)
                return null;

            long indexEnd = 4L + indexSize;
            long indexOffset = 4;
            var dir = new List<Entry>();
            while (indexOffset < indexEnd)
            {
                if (indexEnd - indexOffset < 14)
                    return null;

                int nameLength = file.View.ReadByte (indexOffset++);
                if (nameLength <= 0 || indexEnd - indexOffset < nameLength + 12)
                    return null;

                var encodedName = new byte[nameLength];
                if (file.View.Read (indexOffset, encodedName, 0, (uint)nameLength) != nameLength)
                    return null;
                indexOffset += nameLength;

                string name = SilkyArchiveValidation.DecodeVariableName (encodedName);
                if (null == name)
                    return null;

                uint packedSize = SilkyArchiveValidation.ReadUInt32BE (file, indexOffset);
                uint unpackedSize = SilkyArchiveValidation.ReadUInt32BE (file, indexOffset + 4);
                uint dataOffset = SilkyArchiveValidation.ReadUInt32BE (file, indexOffset + 8);
                indexOffset += 12;

                if (!SilkyArchiveValidation.IsValidEntryRange (file, indexEnd, dataOffset, packedSize, unpackedSize))
                    return null;
                if (dir.Count >= 0x40000)
                    return null;

                var entry = FormatCatalog.Instance.Create<PackedEntry> (name);
                entry.Offset = dataOffset;
                entry.Size = packedSize;
                entry.UnpackedSize = unpackedSize;
                entry.IsPacked = packedSize != unpackedSize;
                dir.Add (entry);
            }

            if (indexOffset != indexEnd || !ArchiveFormat.IsSaneCount (dir.Count) ||
                !SilkyArchiveValidation.ValidateDirectory (dir))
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
                return new SilkyLimitedStream (new LzssStream (input), packed.UnpackedSize, input);
            }
            catch
            {
                input.Dispose();
                throw;
            }
        }

        public override void Create (Stream output, IEnumerable<Entry> list, ResourceOptions options, EntryCallback callback)
        {
            SilkyAi6ArcWriter.Create (output, list, true, callback);
        }
    }

    internal static class SilkyArchiveValidation
    {
        static readonly Encoding NameEncoding = Encodings.cp932.WithFatalFallback();

        internal static bool IsValidEntryRange (ArcView file, long indexEnd, uint offset,
                                                uint packedSize, uint unpackedSize)
        {
            // The stored member is streamed directly from ArcView and its
            // length is UInt32; only the decoded size is constrained by the
            // existing seekable-entry helpers that allocate Int32 capacities.
            if (unpackedSize > int.MaxValue)
                return false;
            if ((packedSize == 0 && unpackedSize != 0) ||
                (packedSize != unpackedSize && unpackedSize == 0))
                return false;
            if (offset < indexEnd || offset > file.MaxOffset || packedSize > file.MaxOffset - offset)
                return false;
            return true;
        }

        internal static string DecodeFixedName (byte[] record, int fieldSize)
        {
            // The fixed field is zero-padded. Trim padding from the end rather
            // than stopping at the first zero: an encrypted CP932 byte inside
            // the name may itself wrap to 0x00. This also preserves the
            // trailing-padding behavior of the earlier AI6WIN opener.
            // Fixed-width names use CP932's normal replacement fallback; the
            // length-prefixed Silky index keeps its strict decoder below.
            int length = fieldSize;
            while (length > 0 && 0 == record[length - 1])
                --length;
            if (0 == length)
                return null;

            var decoded = new byte[length];
            for (int i = 0; i < length; ++i)
            {
                int key = length - i + 1;
                decoded[i] = unchecked ((byte)(record[i] - key));
            }
            return ValidateName (Encodings.cp932.GetString (decoded));
        }

        internal static string DecodeVariableName (byte[] encoded)
        {
            var decoded = new byte[encoded.Length];
            for (int i = encoded.Length - 1; i >= 0; --i)
                decoded[i] = unchecked ((byte)(encoded[i] + encoded.Length - i));
            return ValidateName (NameEncoding.GetString (decoded));
        }

        internal static string ValidateName (string name)
        {
            if (string.IsNullOrWhiteSpace (name) || name.IndexOf ('\0') >= 0)
                return null;
            name = name.Replace ('\\', '/');
            if (!ArchiveFormat.IsValidEntryName (name) || name.StartsWith ("/", StringComparison.Ordinal))
                return null;
            string[] components = name.Split ('/');
            foreach (string component in components)
            {
                if (component.Length == 0 || component == "." || component == "..")
                    return null;
            }
            if (components[0].IndexOf (':') >= 0)
                return null;
            foreach (char c in name)
            {
                if (char.IsControl (c))
                    return null;
            }
            // Do not reject every Windows-reserved filename character at the
            // archive-recognition stage. Some legacy archives contain such
            // names and GARbro historically accepted them; extraction can
            // still report an OS-level path error for an individual member.
            return name;
        }

        internal static bool ValidateDirectory (IList<Entry> entries)
        {
            // Preserve GARbro's historical behavior for duplicate names.
            // ArchiveFileSystem keeps the first case-insensitive name when it
            // builds its lookup table; rejecting the entire archive here would
            // make otherwise readable legacy archives impossible to open.
            // Shared/overlapping data ranges are also valid in some archives.
            return null != entries && entries.Count > 0;
        }

        internal static uint ReadUInt32LE (ArcView file, long offset)
        {
            byte[] b = file.View.ReadBytes (offset, 4);
            if (b.Length != 4)
                throw new InvalidDataException ("Incomplete Silky AI6WIN ARC header.");
            return (uint)b[0] | ((uint)b[1] << 8) | ((uint)b[2] << 16) | ((uint)b[3] << 24);
        }

        internal static uint ReadUInt32BE (ArcView file, long offset)
        {
            byte[] b = file.View.ReadBytes (offset, 4);
            if (b.Length != 4)
                throw new InvalidDataException ("Incomplete Silky AI6WIN ARC index.");
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        internal static uint ReadUInt32BE (byte[] data, int offset)
        {
            return ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) |
                   ((uint)data[offset + 2] << 8) | data[offset + 3];
        }
    }

    internal sealed class SilkyLimitedStream : Stream
    {
        readonly Stream m_input;
        readonly Stream m_packedInput;
        readonly long m_length;
        long m_remaining;
        bool m_validated;
        bool m_disposed;

        public SilkyLimitedStream (Stream input, uint length)
            : this (input, length, null)
        {
        }

        public SilkyLimitedStream (Stream input, uint length, Stream packedInput)
        {
            if (null == input)
                throw new ArgumentNullException ("input");
            m_input = input;
            m_packedInput = packedInput;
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

            int read = m_input.Read (buffer, offset, (int)Math.Min ((long)count, m_remaining));
            if (read <= 0)
                throw new InvalidDataException ("Silky LZSS stream ended before its declared unpacked size.");
            m_remaining -= read;
            if (0 == m_remaining)
                ValidateEnd();
            return read;
        }

        void ValidateEnd ()
        {
            if (m_validated)
                return;
            // For the variable-index Silky variant, packedSize is an exact
            // member boundary. The decoder reads one byte at a time, so any
            // source bytes left here are unconsumed trailing data (or a
            // truncated token), not harmless read-ahead.
            if (null != m_packedInput && m_packedInput.CanSeek &&
                m_packedInput.Position != m_packedInput.Length)
                throw new InvalidDataException ("Silky LZSS member contains bytes not consumed by the declared stream.");
            if (-1 != m_input.ReadByte())
                throw new InvalidDataException ("Silky LZSS stream exceeds its declared unpacked size.");
            // Mark the stream only after every check succeeds. If validation
            // throws, a later read must not silently turn that failure into EOF.
            m_validated = true;
        }

        public override void Flush () { }
        public override long Seek (long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength (long value) { throw new NotSupportedException(); }
        public override void Write (byte[] buffer, int offset, int count) { throw new NotSupportedException(); }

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

    internal static class SilkyAi6ArcWriter
    {
        const int FixedNameSize = 260;
        const int FixedRecordSize = FixedNameSize + 12;
        static readonly Encoding Cp932 = Encodings.cp932.WithFatalFallback();

        sealed class Record
        {
            public Entry Source;
            public string Name;
            public byte[] NameBytes;
            public uint PackedSize;
            public uint UnpackedSize;
            public uint Offset;
        }

        internal static void Create (Stream output, IEnumerable<Entry> sourceList, bool variableIndex, EntryCallback callback)
        {
            if (null == output || !output.CanWrite || !output.CanSeek)
                throw new ArgumentException ("AI6WIN ARC creation requires a writable, seekable stream.", "output");

            var allEntries = sourceList.Where (e => null != e).ToList();
            var byName = new Dictionary<string, Entry> (StringComparer.OrdinalIgnoreCase);
            foreach (var entry in allEntries)
            {
                if (byName.ContainsKey (entry.Name))
                    throw new InvalidDataException ("Duplicate archive member name: " + entry.Name);
                byName.Add (entry.Name, entry);
            }

            var translations = new Dictionary<string, string> (StringComparer.OrdinalIgnoreCase);
            var hlgTranslations = new Dictionary<string, string> (StringComparer.OrdinalIgnoreCase);
            var mapTranslations = new Dictionary<string, string> (StringComparer.OrdinalIgnoreCase);
            var sidecars = new HashSet<string> (StringComparer.OrdinalIgnoreCase);
            foreach (var entry in allEntries)
            {
                if (entry.Name.EndsWith (".mes.txt", StringComparison.OrdinalIgnoreCase))
                {
                    string sourceName = entry.Name.Substring (0, entry.Name.Length - 4);
                    Entry sourceEntry;
                    if (!byName.TryGetValue (sourceName, out sourceEntry))
                        throw new InvalidDataException ("MES translation file has no original template: " + entry.Name);
                    if (!sourceName.EndsWith (".mes", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException ("Invalid MES translation sidecar: " + entry.Name);
                    translations[sourceEntry.Name] = entry.Name;
                    sidecars.Add (entry.Name);
                }
                else if (entry.Name.EndsWith (".hlg.txt", StringComparison.OrdinalIgnoreCase))
                {
                    string sourceName = entry.Name.Substring (0, entry.Name.Length - 4);
                    Entry sourceEntry;
                    if (!byName.TryGetValue (sourceName, out sourceEntry))
                        throw new InvalidDataException ("HLG translation file has no original template: " + entry.Name);
                    if (!sourceName.EndsWith (".hlg", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException ("Invalid HLG translation sidecar: " + entry.Name);
                    hlgTranslations[sourceEntry.Name] = entry.Name;
                    sidecars.Add (entry.Name);
                }
                else if (entry.Name.EndsWith (".map.txt", StringComparison.OrdinalIgnoreCase))
                {
                    if (!variableIndex)
                        throw new InvalidDataException ("Silky MAP translation sidecars can only be used with ARC/AI6WIN-SILKY variable-index archives.");
                    string sourceName = entry.Name.Substring (0, entry.Name.Length - 4);
                    Entry sourceEntry;
                    if (!byName.TryGetValue (sourceName, out sourceEntry))
                        throw new InvalidDataException ("MAP translation file has no original template: " + entry.Name);
                    if (!sourceName.EndsWith (".map", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException ("Invalid MAP translation sidecar: " + entry.Name);
                    mapTranslations[sourceEntry.Name] = entry.Name;
                    sidecars.Add (entry.Name);
                }
            }

            var entries = allEntries.Where (e => !sidecars.Contains (e.Name)).ToList();
            if (entries.Count == 0)
                throw new InvalidOperationException ("Archive is empty");
            if (!ArchiveFormat.IsSaneCount (entries.Count))
                throw new InvalidDataException ("AI6WIN ARC member count is outside the supported range.");

            var records = new List<Record> (entries.Count);
            long indexSize = 0;
            foreach (var entry in entries)
            {
                string name = entry.Name.Replace ('\\', '/');
                if (null == SilkyArchiveValidation.ValidateName (name))
                    throw new InvalidDataException ("Invalid AI6WIN archive member name: " + entry.Name);
                byte[] nameBytes;
                try
                {
                    nameBytes = Cp932.GetBytes (name);
                }
                catch (EncoderFallbackException X)
                {
                    throw new InvalidDataException ("AI6WIN member name cannot be encoded as CP932: " + name, X);
                }

                if (variableIndex)
                {
                    if (nameBytes.Length > 255)
                        throw new InvalidDataException ("Silky ARC member name exceeds 255 bytes: " + name);
                    indexSize += 1 + nameBytes.Length + 12;
                }
                else
                {
                    if (nameBytes.Length > FixedNameSize)
                        throw new InvalidDataException ("AI6WIN ARC member name exceeds 260 bytes: " + name);
                    indexSize += FixedRecordSize;
                }
                if (indexSize > uint.MaxValue)
                    throw new InvalidDataException ("AI6WIN ARC index exceeds the format size limit.");
                records.Add (new Record { Source = entry, Name = name, NameBytes = nameBytes });
            }

            long dataOffset = 4 + indexSize;
            if (dataOffset > uint.MaxValue)
                throw new InvalidDataException ("AI6WIN ARC index is too large.");

            output.Position = 0;
            output.SetLength (0);
            WriteUInt32LE (output, variableIndex ? (uint)indexSize : (uint)records.Count);
            WriteZeros (output, indexSize);
            output.Position = dataOffset;

            if (null != callback)
                callback (records.Count + 1, null, null);

            for (int i = 0; i < records.Count; ++i)
            {
                Record record = records[i];
                if (null != callback)
                    callback (i, record.Source, arcStrings.MsgAddingFile);

                long start = output.Position;
                if (start > uint.MaxValue)
                    throw new InvalidDataException ("AI6WIN ARC exceeds its 4 GiB offset limit.");
                record.Offset = (uint)start;

                string translationPath;
                byte[] data = null;
                if (translations.TryGetValue (record.Source.Name, out translationPath))
                {
                    byte[] original = ReadMemberBytes (record.Source.Name, record.Name);
                    string translatedText = File.ReadAllText (translationPath, new UTF8Encoding (false, true));
                    data = SilkyMesScriptFormat.CompileToBytes (original, translatedText);
                }
                else if (hlgTranslations.TryGetValue (record.Source.Name, out translationPath))
                {
                    byte[] original = ReadMemberBytes (record.Source.Name, record.Name);
                    string translatedText = SilkyHlgScriptFormat.ReadUtf8TextFile (translationPath);
                    data = SilkyHlgScriptFormat.CompileToBytes (original, translatedText);
                }
                else if (mapTranslations.TryGetValue (record.Source.Name, out translationPath))
                {
                    byte[] original = ReadMemberBytes (record.Source.Name, record.Name);
                    string translatedText = SilkyMapScriptFormat.ReadUtf8TextFile (translationPath);
                    data = SilkyMapScriptFormat.CompileToBytes (original, translatedText);
                }

                string extension = Path.GetExtension (record.Name).TrimStart ('.').ToLowerInvariant();
                bool shouldCompress = ShouldCompress (extension, variableIndex);
                if (null != data || shouldCompress)
                {
                    if (null == data)
                        data = ReadMemberBytes (record.Source.Name, record.Name);
                    byte[] packed = shouldCompress ? SilkyLzssEncoder.Compress (data) : data;
                    if (shouldCompress && packed.Length < data.Length)
                    {
                        output.Write (packed, 0, packed.Length);
                        record.PackedSize = (uint)packed.Length;
                        record.UnpackedSize = (uint)data.Length;
                    }
                    else
                    {
                        output.Write (data, 0, data.Length);
                        record.PackedSize = (uint)data.Length;
                        record.UnpackedSize = (uint)data.Length;
                    }
                }
                else
                {
                    using (var input = File.OpenRead (record.Source.Name))
                    {
                        input.CopyTo (output);
                        long copied = output.Position - start;
                        if (copied > uint.MaxValue)
                            throw new InvalidDataException ("AI6WIN ARC member exceeds the 4 GiB size limit: " + record.Name);
                        record.PackedSize = record.UnpackedSize = (uint)copied;
                    }
                }

                if (output.Position > uint.MaxValue)
                    throw new InvalidDataException ("AI6WIN ARC exceeds its 4 GiB offset limit.");
            }

            long archiveEnd = output.Position;
            output.Position = 4;
            foreach (Record record in records)
            {
                if (variableIndex)
                {
                    output.WriteByte ((byte)record.NameBytes.Length);
                    WriteVariableName (output, record.NameBytes);
                }
                else
                {
                    WriteFixedName (output, record.NameBytes);
                }
                WriteUInt32BE (output, record.PackedSize);
                WriteUInt32BE (output, record.UnpackedSize);
                WriteUInt32BE (output, record.Offset);
            }
            if (null != callback)
                callback (records.Count, null, arcStrings.MsgWritingIndex);
            output.Position = archiveEnd;
        }

        static byte[] ReadMemberBytes (string path, string archiveName)
        {
            var info = new FileInfo (path);
            if (info.Length > int.MaxValue)
                throw new InvalidDataException ("Compressed AI6WIN member exceeds the supported in-memory limit: " + archiveName);
            return File.ReadAllBytes (path);
        }

        static bool ShouldCompress (string extension, bool variableIndex)
        {
            if (variableIndex)
                return extension == "mes" || extension == "lib" || extension == "area" ||
                       extension == "bin" || extension == "brt" || extension == "hlg" ||
                       extension == "map" || extension == "mp3";
            return extension == "mes" || extension == "lib" || extension == "area" ||
                   extension == "ax" || extension == "bin" || extension == "mov";
        }

        static void WriteFixedName (Stream output, byte[] nameBytes)
        {
            var field = new byte[FixedNameSize];
            for (int i = 0; i < nameBytes.Length; ++i)
            {
                int key = nameBytes.Length - i + 1;
                field[i] = unchecked ((byte)(nameBytes[i] + key));
                if (0 == field[i])
                    throw new InvalidDataException ("AI6WIN fixed-width filename cannot contain an encoded null byte: " + Encodings.cp932.GetString (nameBytes));
            }
            output.Write (field, 0, field.Length);
        }

        static void WriteVariableName (Stream output, byte[] nameBytes)
        {
            for (int i = 0; i < nameBytes.Length; ++i)
            {
                int key = nameBytes.Length - i;
                output.WriteByte (unchecked ((byte)(nameBytes[i] - key)));
            }
        }

        static void WriteZeros (Stream output, long count)
        {
            var zeros = new byte[0x4000];
            while (count > 0)
            {
                int chunk = (int)Math.Min ((long)zeros.Length, count);
                output.Write (zeros, 0, chunk);
                count -= chunk;
            }
        }

        static void WriteUInt32LE (Stream output, uint value)
        {
            output.WriteByte ((byte)value);
            output.WriteByte ((byte)(value >> 8));
            output.WriteByte ((byte)(value >> 16));
            output.WriteByte ((byte)(value >> 24));
        }

        static void WriteUInt32BE (Stream output, uint value)
        {
            output.WriteByte ((byte)(value >> 24));
            output.WriteByte ((byte)(value >> 16));
            output.WriteByte ((byte)(value >> 8));
            output.WriteByte ((byte)value);
        }
    }

    internal static class SilkyLzssEncoder
    {
        const int WindowSize = 0x1000;
        const int MaxMatch = 18;
        const int MinMatch = 3;
        const int InitialPosition = 0xFEE;

        sealed class PositionList
        {
            public readonly List<int> Items = new List<int>();
            public int First;
        }

        internal static byte[] Compress (byte[] input)
        {
            if (null == input)
                throw new ArgumentNullException ("input");
            if (input.Length == 0)
                return new byte[0];

            var output = new MemoryStream (input.Length);
            var index = new Dictionary<int, PositionList>();
            int position = 0;
            while (position < input.Length)
            {
                long controlPosition = output.Position;
                output.WriteByte (0);
                byte control = 0;

                for (int bit = 1; bit <= 0x80 && position < input.Length; bit <<= 1)
                {
                    int matchPosition;
                    int matchLength;
                    FindMatch (input, position, index, out matchPosition, out matchLength);
                    int consumed;
                    if (matchLength >= MinMatch)
                    {
                        int ringPosition = (InitialPosition + matchPosition) & (WindowSize - 1);
                        output.WriteByte ((byte)ringPosition);
                        output.WriteByte ((byte)(((ringPosition >> 4) & 0xF0) | (matchLength - MinMatch)));
                        consumed = matchLength;
                    }
                    else
                    {
                        control |= (byte)bit;
                        output.WriteByte (input[position]);
                        consumed = 1;
                    }

                    for (int i = 0; i < consumed; ++i)
                        AddPosition (input, position + i, index);
                    position += consumed;
                }

                long end = output.Position;
                output.Position = controlPosition;
                output.WriteByte (control);
                output.Position = end;
            }
            return output.ToArray();
        }

        static void FindMatch (byte[] input, int position, Dictionary<int, PositionList> index,
                               out int matchPosition, out int matchLength)
        {
            matchPosition = -1;
            matchLength = 0;
            if (position + MinMatch > input.Length)
                return;
            int key = MakeKey (input, position);
            PositionList list;
            if (!index.TryGetValue (key, out list))
                return;

            int maximum = Math.Min (MaxMatch, input.Length - position);
            for (int i = list.Items.Count - 1; i >= list.First; --i)
            {
                int candidate = list.Items[i];
                int distance = position - candidate;
                if (distance <= 0)
                    continue;
                if (distance > WindowSize)
                    break;

                int length = 0;
                while (length < maximum && input[candidate + length] == input[position + length])
                    ++length;
                if (length > matchLength)
                {
                    matchPosition = candidate;
                    matchLength = length;
                    if (length == maximum)
                        break;
                }
            }
        }

        static void AddPosition (byte[] input, int position, Dictionary<int, PositionList> index)
        {
            if (position + MinMatch > input.Length)
                return;
            int key = MakeKey (input, position);
            PositionList list;
            if (!index.TryGetValue (key, out list))
            {
                list = new PositionList();
                index.Add (key, list);
            }
            list.Items.Add (position);
            int minimum = position - WindowSize;
            while (list.First < list.Items.Count && list.Items[list.First] < minimum)
                ++list.First;
            if (list.First > 256 && list.First * 2 > list.Items.Count)
            {
                list.Items.RemoveRange (0, list.First);
                list.First = 0;
            }
        }

        static int MakeKey (byte[] input, int position)
        {
            return (input[position] << 16) | (input[position + 1] << 8) | input[position + 2];
        }
    }

    /// <summary>
    /// Lossless-structure-aware text conversion for Silky HLG language tables.
    /// The original table and all existing bytes are retained; changed strings
    /// are appended and only their corresponding absolute offsets are updated.
    /// </summary>
    [Export(typeof(ScriptFormat))]
    public class SilkyHlgScriptFormat : GenericScriptFormat
    {
        const string TextHeader = "#GARbro-SILKY-HLG\t1";
        const string FieldsHeader = "#FIELDS\tINDEX\tJA\tEN\tZH";
        const uint MaxRecords = 0x10000;
        static readonly Encoding Utf8 = new UTF8Encoding (false, true);

        sealed class HlgDocument
        {
            public uint Count;
            public string[][] Values;
        }

        // HLG is a string-table resource, not a MES dialogue script. Keep its
        // generic entry type so the existing "Extract text" filter does not
        // unexpectedly suppress binary HLG members.
        public override string Type { get { return string.Empty; } }
        public override string Tag { get { return "SILKY/HLG"; } }
        public override string Description { get { return "Silky Engine HLG multilingual string table"; } }
        public override uint Signature { get { return 0; } }

        public SilkyHlgScriptFormat ()
        {
            Extensions = new[] { "hlg" };
        }

        public override bool IsScript (IBinaryStream file)
        {
            if (null == file)
                return false;
            long oldPosition = file.Position;
            try
            {
                file.Position = 0;
                ParseDocument (ReadAll (file.AsStream));
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return false;
            }
            finally
            {
                file.Position = oldPosition;
            }
        }

        public override Stream ConvertFrom (IBinaryStream file)
        {
            if (null == file)
                throw new ArgumentNullException ("file");
            long oldPosition = file.Position;
            try
            {
                file.Position = 0;
                HlgDocument document = ParseDocument (ReadAll (file.AsStream));
                byte[] body = Utf8.GetBytes (SerializeText (document));
                byte[] preamble = Encoding.UTF8.GetPreamble();
                var result = new byte[preamble.Length + body.Length];
                Buffer.BlockCopy (preamble, 0, result, 0, preamble.Length);
                Buffer.BlockCopy (body, 0, result, preamble.Length, body.Length);
                return new BinMemoryStream (result, file.Name);
            }
            finally
            {
                file.Position = oldPosition;
            }
        }

        public override Stream ConvertBack (IBinaryStream file)
        {
            if (null == file)
                throw new ArgumentNullException ("file");
            string textPath = file.Name;
            if (string.IsNullOrEmpty (textPath) || !textPath.EndsWith (".txt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException ("Silky HLG import requires an exported .HLG.txt file beside its original .HLG template.");
            string templatePath = textPath.Substring (0, textPath.Length - 4);
            if (!File.Exists (templatePath))
                throw new FileNotFoundException ("The original HLG template is required for safe reassembly.", templatePath);

            long oldPosition = file.Position;
            try
            {
                file.Position = 0;
                string text = ReadUtf8Text (file.AsStream);
                byte[] original = File.ReadAllBytes (templatePath);
                byte[] rebuilt = CompileToBytes (original, text);
                return new BinMemoryStream (rebuilt, templatePath);
            }
            finally
            {
                file.Position = oldPosition;
            }
        }

        internal static byte[] CompileToBytes (byte[] original, string translatedText)
        {
            HlgDocument document = ParseDocument (original);
            string[][] translated = ParseText (translatedText, document.Count);
            bool changed = false;
            for (int i = 0; i < (int)document.Count; ++i)
            {
                for (int language = 0; language < 3; ++language)
                {
                    if (!string.Equals (document.Values[i][language], translated[i][language], StringComparison.Ordinal))
                        changed = true;
                }
            }
            if (!changed)
                return (byte[])original.Clone();

            using (var output = new MemoryStream (original.Length))
            {
                output.Write (original, 0, original.Length);
                var changedOffsets = new List<KeyValuePair<int, uint>>();
                for (int i = 0; i < (int)document.Count; ++i)
                {
                    for (int language = 0; language < 3; ++language)
                    {
                        if (string.Equals (document.Values[i][language], translated[i][language], StringComparison.Ordinal))
                            continue;

                        byte[] encoded;
                        try
                        {
                            encoded = Utf8.GetBytes (translated[i][language]);
                        }
                        catch (EncoderFallbackException X)
                        {
                            throw new InvalidDataException ("HLG text contains an invalid Unicode sequence at record " + i + ".", X);
                        }
                        if (output.Position > uint.MaxValue || output.Position + encoded.Length + 1L > uint.MaxValue)
                            throw new InvalidDataException ("Rebuilt HLG exceeds the 32-bit string-offset limit.");

                        uint newOffset = (uint)output.Position;
                        output.Write (encoded, 0, encoded.Length);
                        output.WriteByte (0);
                        int offsetField = checked (4 + (i * 3 + language) * 4);
                        changedOffsets.Add (new KeyValuePair<int, uint> (offsetField, newOffset));
                    }
                }

                if (output.Length > int.MaxValue)
                    throw new InvalidDataException ("Rebuilt HLG exceeds the supported in-memory size limit.");
                byte[] rebuilt = output.ToArray();
                foreach (var item in changedOffsets)
                    WriteUInt32LE (rebuilt, item.Key, item.Value);

                // A second strict parse is mandatory before the rebuilt bytes are accepted.
                HlgDocument verified = ParseDocument (rebuilt);
                if (verified.Count != document.Count)
                    throw new InvalidDataException ("Rebuilt HLG record count verification failed.");
                for (int i = 0; i < (int)document.Count; ++i)
                {
                    for (int language = 0; language < 3; ++language)
                    {
                        if (!string.Equals (verified.Values[i][language], translated[i][language], StringComparison.Ordinal))
                            throw new InvalidDataException ("Rebuilt HLG string verification failed at record " + i + ", language " + language + ".");
                    }
                }
                return rebuilt;
            }
        }

        static HlgDocument ParseDocument (byte[] data)
        {
            if (null == data || data.Length < 4)
                throw new InvalidDataException ("HLG file is too short.");
            uint count = ReadUInt32LE (data, 0);
            long tableEnd = 4L + (long)count * 12;
            if (count == 0 || count > MaxRecords || tableEnd > data.Length)
                throw new InvalidDataException ("Invalid HLG record table size.");

            var document = new HlgDocument
            {
                Count = count,
                Values = new string[(int)count][],
            };
            for (int i = 0; i < (int)count; ++i)
            {
                document.Values[i] = new string[3];
                for (int language = 0; language < 3; ++language)
                {
                    int fieldOffset = checked (4 + (i * 3 + language) * 4);
                    uint stringOffset = ReadUInt32LE (data, fieldOffset);
                    if (stringOffset < tableEnd || stringOffset >= data.Length)
                        throw new InvalidDataException ("HLG string offset is outside the string pool at record " + i + ".");

                    int end = (int)stringOffset;
                    while (end < data.Length && data[end] != 0)
                        ++end;
                    if (end >= data.Length)
                        throw new InvalidDataException ("HLG string is missing its NUL terminator at record " + i + ".");
                    document.Values[i][language] = Utf8.GetString (data, (int)stringOffset, end - (int)stringOffset);
                }
            }
            return document;
        }

        static string SerializeText (HlgDocument document)
        {
            var output = new StringBuilder();
            output.AppendLine (TextHeader);
            output.Append ("#COUNT\t").AppendLine (document.Count.ToString (System.Globalization.CultureInfo.InvariantCulture));
            output.AppendLine (FieldsHeader);
            for (int i = 0; i < (int)document.Count; ++i)
            {
                output.Append (i.ToString (System.Globalization.CultureInfo.InvariantCulture)).Append ('\t');
                output.Append (EscapeCell (document.Values[i][0])).Append ('\t');
                output.Append (EscapeCell (document.Values[i][1])).Append ('\t');
                output.AppendLine (EscapeCell (document.Values[i][2]));
            }
            return output.ToString();
        }

        static string[][] ParseText (string text, uint expectedCount)
        {
            if (null == text)
                throw new InvalidDataException ("HLG translation text is empty.");
            // ReadUtf8TextFile / ReadUtf8Text remove one UTF-8 preamble. Do not
            // strip another here: a duplicate BOM must remain visible and fail
            // the exact HLG header check below.

            using (var reader = new StringReader (text))
            {
                if (!string.Equals (reader.ReadLine(), TextHeader, StringComparison.Ordinal))
                    throw new InvalidDataException ("Invalid HLG translation header.");
                string countLine = reader.ReadLine();
                if (null == countLine)
                    throw new InvalidDataException ("HLG translation count is missing.");
                string[] countFields = countLine.Split ('\t');
                uint count;
                if (countFields.Length != 2 || countFields[0] != "#COUNT" ||
                    !uint.TryParse (countFields[1], System.Globalization.NumberStyles.None,
                                    System.Globalization.CultureInfo.InvariantCulture, out count) || count != expectedCount)
                    throw new InvalidDataException ("HLG translation record count does not match the original file.");
                if (!string.Equals (reader.ReadLine(), FieldsHeader, StringComparison.Ordinal))
                    throw new InvalidDataException ("Invalid HLG translation field header.");

                var values = new string[(int)expectedCount][];
                for (int i = 0; i < (int)expectedCount; ++i)
                {
                    string line = reader.ReadLine();
                    if (null == line)
                        throw new InvalidDataException ("HLG translation is missing record " + i + ".");
                    string[] fields = line.Split ('\t');
                    uint index;
                    if (fields.Length != 4 ||
                        !uint.TryParse (fields[0], System.Globalization.NumberStyles.None,
                                        System.Globalization.CultureInfo.InvariantCulture, out index) || index != (uint)i)
                        throw new InvalidDataException ("HLG translation row order or column count changed at record " + i + ".");
                    values[i] = new string[3];
                    for (int language = 0; language < 3; ++language)
                        values[i][language] = UnescapeCell (fields[language + 1], i);
                }
                if (null != reader.ReadLine())
                    throw new InvalidDataException ("HLG translation contains unexpected extra rows.");
                return values;
            }
        }

        static string EscapeCell (string value)
        {
            var output = new StringBuilder (value.Length);
            foreach (char c in value)
            {
                switch (c)
                {
                case '\\': output.Append ("\\\\"); break;
                case '\t': output.Append ("\\t"); break;
                case '\r': output.Append ("\\r"); break;
                case '\n': output.Append ("\\n"); break;
                case '\0': throw new InvalidDataException ("HLG strings cannot contain NUL characters.");
                default: output.Append (c); break;
                }
            }
            return output.ToString();
        }

        static string UnescapeCell (string value, int record)
        {
            var output = new StringBuilder (value.Length);
            for (int i = 0; i < value.Length; ++i)
            {
                char c = value[i];
                if (c == '\0')
                    throw new InvalidDataException ("HLG text contains a NUL character at record " + record + ".");
                if (c != '\\')
                {
                    output.Append (c);
                    continue;
                }
                if (++i >= value.Length)
                    throw new InvalidDataException ("HLG text ends with an incomplete escape at record " + record + ".");
                switch (value[i])
                {
                case '\\': output.Append ('\\'); break;
                case 't': output.Append ('\t'); break;
                case 'r': output.Append ('\r'); break;
                case 'n': output.Append ('\n'); break;
                default: throw new InvalidDataException ("Unsupported HLG text escape at record " + record + ".");
                }
            }
            // Reject invalid surrogate sequences before any bytes are written.
            try
            {
                Utf8.GetByteCount (output.ToString());
            }
            catch (EncoderFallbackException X)
            {
                throw new InvalidDataException ("HLG text contains an invalid Unicode sequence at record " + record + ".", X);
            }
            return output.ToString();
        }

        internal static string ReadUtf8TextFile (string path)
        {
            byte[] bytes = File.ReadAllBytes (path);
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            try
            {
                return Utf8.GetString (bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException X)
            {
                throw new InvalidDataException ("HLG translation sidecar must be valid UTF-8.", X);
            }
        }

        static string ReadUtf8Text (Stream input)
        {
            byte[] bytes = ReadAll (input);
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            try
            {
                return Utf8.GetString (bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException X)
            {
                throw new InvalidDataException ("HLG translation sidecar must be valid UTF-8.", X);
            }
        }

        static byte[] ReadAll (Stream input)
        {
            if (null == input)
                throw new ArgumentNullException ("input");
            if (input.CanSeek)
                input.Position = 0;
            using (var copy = new MemoryStream())
            {
                input.CopyTo (copy);
                return copy.ToArray();
            }
        }

        static uint ReadUInt32LE (byte[] data, int offset)
        {
            if (null == data || offset < 0 || offset > data.Length - 4)
                throw new InvalidDataException ("Incomplete HLG table field.");
            return (uint)data[offset] | ((uint)data[offset + 1] << 8) |
                   ((uint)data[offset + 2] << 16) | ((uint)data[offset + 3] << 24);
        }

        static void WriteUInt32LE (byte[] data, int offset, uint value)
        {
            if (null == data || offset < 0 || offset > data.Length - 4)
                throw new InvalidDataException ("Incomplete HLG output table field.");
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }
    }

    /// <summary>
    /// Lossless-structure-aware text export/import for Silky MAP string tables.
    /// Only string values are editable; original row order, IDs and table
    /// offsets are anchored to the adjacent binary template.
    /// </summary>
    [Export(typeof(ScriptFormat))]
    public class SilkyMapScriptFormat : GenericScriptFormat
    {
        const string TextHeader = "#GARbro-SILKY-MAP\t1";
        const string FieldsHeader = "#FIELDS\tINDEX\tID\tOFFSET\tTEXT";
        const uint MaxRecords = 0x10000;
        static readonly Encoding Utf8 = new UTF8Encoding (false, true);
        static readonly Encoding Utf16LE = new UnicodeEncoding (false, false, true);

        sealed class MapRecord
        {
            public uint Id;
            public uint Offset;
            public string Text;
        }

        sealed class MapDocument
        {
            public uint Count;
            public string SourceSha256;
            public List<MapRecord> Records;
        }

        public override string Type { get { return string.Empty; } }
        public override string Tag { get { return "SILKY/MAP"; } }
        public override string Description { get { return "Silky Engine MAP UTF-16LE string table"; } }
        public override uint Signature { get { return 0; } }

        public SilkyMapScriptFormat ()
        {
            Extensions = new[] { "map" };
        }

        public override bool IsScript (IBinaryStream file)
        {
            if (null == file)
                return false;
            long oldPosition = file.Position;
            try
            {
                file.Position = 0;
                ParseDocument (ReadAll (file.AsStream));
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return false;
            }
            finally
            {
                file.Position = oldPosition;
            }
        }

        public override Stream ConvertFrom (IBinaryStream file)
        {
            if (null == file)
                throw new ArgumentNullException ("file");
            long oldPosition = file.Position;
            try
            {
                file.Position = 0;
                MapDocument document = ParseDocument (ReadAll (file.AsStream));
                byte[] body = Utf8.GetBytes (SerializeText (document));
                byte[] preamble = Encoding.UTF8.GetPreamble();
                var result = new byte[preamble.Length + body.Length];
                Buffer.BlockCopy (preamble, 0, result, 0, preamble.Length);
                Buffer.BlockCopy (body, 0, result, preamble.Length, body.Length);
                return new BinMemoryStream (result, file.Name);
            }
            finally
            {
                file.Position = oldPosition;
            }
        }

        public override Stream ConvertBack (IBinaryStream file)
        {
            if (null == file)
                throw new ArgumentNullException ("file");
            string textPath = file.Name;
            if (string.IsNullOrEmpty (textPath) || !textPath.EndsWith (".txt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException ("Silky MAP import requires an exported .MAP.txt file beside its original .MAP template.");
            string templatePath = textPath.Substring (0, textPath.Length - 4);
            if (!File.Exists (templatePath))
                throw new FileNotFoundException ("The original MAP template is required for safe reassembly.", templatePath);

            long oldPosition = file.Position;
            try
            {
                file.Position = 0;
                string text = ReadUtf8Text (file.AsStream);
                byte[] original = File.ReadAllBytes (templatePath);
                byte[] rebuilt = CompileToBytes (original, text);
                return new BinMemoryStream (rebuilt, templatePath);
            }
            finally
            {
                file.Position = oldPosition;
            }
        }

        internal static byte[] CompileToBytes (byte[] original, string translatedText)
        {
            MapDocument document = ParseDocument (original);
            string[] translated = ParseText (translatedText, document);
            bool changed = false;
            for (int i = 0; i < document.Records.Count; ++i)
            {
                if (!string.Equals (document.Records[i].Text, translated[i], StringComparison.Ordinal))
                    changed = true;
            }
            if (!changed)
                return (byte[])original.Clone();

            using (var output = new MemoryStream (original.Length))
            {
                output.Write (original, 0, original.Length);
                var changedOffsets = new List<KeyValuePair<int, uint>>();
                for (int i = 0; i < document.Records.Count; ++i)
                {
                    if (string.Equals (document.Records[i].Text, translated[i], StringComparison.Ordinal))
                        continue;

                    byte[] encoded;
                    try
                    {
                        encoded = Utf16LE.GetBytes (translated[i]);
                    }
                    catch (EncoderFallbackException X)
                    {
                        throw new InvalidDataException ("MAP text contains an invalid Unicode sequence at row " + i + ".", X);
                    }
                    // UTF-16LE string starts must remain 2-byte aligned even
                    // when an unusual original file has an odd trailing byte.
                    if (0 != (output.Position & 1))
                    {
                        if (output.Position >= int.MaxValue)
                            throw new InvalidDataException ("Rebuilt MAP exceeds the supported in-memory size limit.");
                        output.WriteByte (0);
                    }
                    long newEnd = output.Position + encoded.Length + 2L;
                    if (output.Position > uint.MaxValue || newEnd > uint.MaxValue || newEnd > int.MaxValue)
                        throw new InvalidDataException ("Rebuilt MAP exceeds the supported 32-bit offset or in-memory size limit.");

                    uint newOffset = (uint)output.Position;
                    output.Write (encoded, 0, encoded.Length);
                    output.WriteByte (0);
                    output.WriteByte (0);
                    changedOffsets.Add (new KeyValuePair<int, uint> (checked (4 + i * 8 + 4), newOffset));
                }

                byte[] rebuilt = output.ToArray();
                foreach (var item in changedOffsets)
                    WriteUInt32LE (rebuilt, item.Key, item.Value);

                // Reparse the final bytes and verify every immutable ID and
                // every translated string before returning a rebuilt member.
                MapDocument verified = ParseDocument (rebuilt);
                if (verified.Count != document.Count)
                    throw new InvalidDataException ("Rebuilt MAP record count verification failed.");
                for (int i = 0; i < document.Records.Count; ++i)
                {
                    if (verified.Records[i].Id != document.Records[i].Id ||
                        !string.Equals (verified.Records[i].Text, translated[i], StringComparison.Ordinal))
                        throw new InvalidDataException ("Rebuilt MAP verification failed at row " + i + ".");
                }
                return rebuilt;
            }
        }

        static MapDocument ParseDocument (byte[] data)
        {
            if (null == data || data.Length < 4)
                throw new InvalidDataException ("MAP file is too short.");
            uint count = ReadUInt32LE (data, 0);
            long tableEnd = 4L + (long)count * 8;
            if (count == 0 || count > MaxRecords || tableEnd > data.Length)
                throw new InvalidDataException ("Invalid MAP record table size.");

            var document = new MapDocument
            {
                Count = count,
                SourceSha256 = ComputeSha256 (data),
                Records = new List<MapRecord> ((int)count),
            };
            for (int i = 0; i < (int)count; ++i)
            {
                int recordOffset = checked (4 + i * 8);
                uint id = ReadUInt32LE (data, recordOffset);
                uint stringOffset = ReadUInt32LE (data, recordOffset + 4);
                if (stringOffset < tableEnd || (stringOffset & 1) != 0 || stringOffset > data.Length - 2)
                    throw new InvalidDataException ("MAP string offset is outside the UTF-16LE string pool at row " + i + ".");

                int end = (int)stringOffset;
                while (end <= data.Length - 2 && (data[end] != 0 || data[end + 1] != 0))
                    end += 2;
                if (end > data.Length - 2)
                    throw new InvalidDataException ("MAP string is missing its UTF-16LE terminator at row " + i + ".");

                string value;
                try
                {
                    value = Utf16LE.GetString (data, (int)stringOffset, end - (int)stringOffset);
                }
                catch (DecoderFallbackException X)
                {
                    throw new InvalidDataException ("MAP string contains invalid UTF-16LE at row " + i + ".", X);
                }
                document.Records.Add (new MapRecord { Id = id, Offset = stringOffset, Text = value });
            }
            return document;
        }

        static string SerializeText (MapDocument document)
        {
            var output = new StringBuilder();
            output.AppendLine (TextHeader);
            output.Append ("#COUNT\t").AppendLine (document.Count.ToString (System.Globalization.CultureInfo.InvariantCulture));
            output.Append ("#SOURCE_SHA256\t").AppendLine (document.SourceSha256);
            output.AppendLine (FieldsHeader);
            for (int i = 0; i < document.Records.Count; ++i)
            {
                MapRecord record = document.Records[i];
                output.Append (i.ToString (System.Globalization.CultureInfo.InvariantCulture)).Append ('\t');
                output.Append (record.Id.ToString (System.Globalization.CultureInfo.InvariantCulture)).Append ('\t');
                output.Append ("0x").Append (record.Offset.ToString ("X8", System.Globalization.CultureInfo.InvariantCulture)).Append ('\t');
                output.AppendLine (EscapeCell (record.Text));
            }
            return output.ToString();
        }

        static string[] ParseText (string text, MapDocument original)
        {
            if (null == text)
                throw new InvalidDataException ("MAP translation text is empty.");
            // ReadUtf8TextFile / ReadUtf8Text remove one UTF-8 preamble. Do not
            // strip another here: a duplicate BOM must remain visible and fail
            // the exact header check below.

            using (var reader = new StringReader (text))
            {
                if (!string.Equals (reader.ReadLine(), TextHeader, StringComparison.Ordinal))
                    throw new InvalidDataException ("Invalid MAP translation header.");
                string countLine = reader.ReadLine();
                if (null == countLine)
                    throw new InvalidDataException ("MAP translation count is missing.");
                string[] countFields = countLine.Split ('\t');
                uint count;
                if (countFields.Length != 2 || countFields[0] != "#COUNT" ||
                    !uint.TryParse (countFields[1], System.Globalization.NumberStyles.None,
                                    System.Globalization.CultureInfo.InvariantCulture, out count) || count != original.Count)
                    throw new InvalidDataException ("MAP translation record count does not match the original file.");
                string sourceHashLine = reader.ReadLine();
                if (null == sourceHashLine || !sourceHashLine.StartsWith ("#SOURCE_SHA256\t", StringComparison.Ordinal))
                    throw new InvalidDataException ("MAP source fingerprint is missing.");
                string sourceHash = sourceHashLine.Substring ("#SOURCE_SHA256\t".Length);
                if (!string.Equals (sourceHash, original.SourceSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException ("MAP translation sidecar does not match the exact original binary template.");
                if (!string.Equals (reader.ReadLine(), FieldsHeader, StringComparison.Ordinal))
                    throw new InvalidDataException ("Invalid MAP translation field header.");

                var values = new string[original.Records.Count];
                for (int i = 0; i < original.Records.Count; ++i)
                {
                    string line = reader.ReadLine();
                    if (null == line)
                        throw new InvalidDataException ("MAP translation is missing row " + i + ".");
                    string[] fields = line.Split ('\t');
                    uint index, id, offset;
                    if (fields.Length != 4 ||
                        !uint.TryParse (fields[0], System.Globalization.NumberStyles.None,
                                        System.Globalization.CultureInfo.InvariantCulture, out index) || index != (uint)i ||
                        !uint.TryParse (fields[1], System.Globalization.NumberStyles.None,
                                        System.Globalization.CultureInfo.InvariantCulture, out id) || id != original.Records[i].Id ||
                        fields[2].Length != 10 || !fields[2].StartsWith ("0x", StringComparison.OrdinalIgnoreCase) ||
                        !uint.TryParse (fields[2].Substring (2), System.Globalization.NumberStyles.HexNumber,
                                        System.Globalization.CultureInfo.InvariantCulture, out offset) || offset != original.Records[i].Offset)
                        throw new InvalidDataException ("MAP row order, ID, original offset or field count changed at row " + i + ".");
                    values[i] = UnescapeCell (fields[3], i);
                }
                if (null != reader.ReadLine())
                    throw new InvalidDataException ("MAP translation contains unexpected extra rows.");
                return values;
            }
        }

        static string EscapeCell (string value)
        {
            var output = new StringBuilder (value.Length);
            foreach (char c in value)
            {
                switch (c)
                {
                case '\\': output.Append ("\\\\"); break;
                case '\t': output.Append ("\\t"); break;
                case '\r': output.Append ("\\r"); break;
                case '\n': output.Append ("\\n"); break;
                case '\0': throw new InvalidDataException ("MAP strings cannot contain NUL characters.");
                default: output.Append (c); break;
                }
            }
            return output.ToString();
        }

        static string UnescapeCell (string value, int row)
        {
            var output = new StringBuilder (value.Length);
            for (int i = 0; i < value.Length; ++i)
            {
                char c = value[i];
                if (c == '\0')
                    throw new InvalidDataException ("MAP translation contains a NUL character at row " + row + ".");
                if (c != '\\')
                {
                    output.Append (c);
                    continue;
                }
                if (++i >= value.Length)
                    throw new InvalidDataException ("MAP translation ends with an incomplete escape at row " + row + ".");
                switch (value[i])
                {
                case '\\': output.Append ('\\'); break;
                case 't': output.Append ('\t'); break;
                case 'r': output.Append ('\r'); break;
                case 'n': output.Append ('\n'); break;
                default: throw new InvalidDataException ("Unsupported MAP text escape at row " + row + ".");
                }
            }
            try
            {
                Utf16LE.GetByteCount (output.ToString());
            }
            catch (EncoderFallbackException X)
            {
                throw new InvalidDataException ("MAP translation contains an invalid Unicode sequence at row " + row + ".", X);
            }
            return output.ToString();
        }

        static string ComputeSha256 (byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash (data);
                var output = new StringBuilder (hash.Length * 2);
                foreach (byte value in hash)
                    output.Append (value.ToString ("X2", System.Globalization.CultureInfo.InvariantCulture));
                return output.ToString();
            }
        }

        internal static string ReadUtf8TextFile (string path)
        {
            byte[] bytes = File.ReadAllBytes (path);
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            try
            {
                return Utf8.GetString (bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException X)
            {
                throw new InvalidDataException ("MAP translation sidecar must be valid UTF-8.", X);
            }
        }

        static string ReadUtf8Text (Stream input)
        {
            byte[] bytes = ReadAll (input);
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            try
            {
                return Utf8.GetString (bytes, offset, bytes.Length - offset);
            }
            catch (DecoderFallbackException X)
            {
                throw new InvalidDataException ("MAP translation sidecar must be valid UTF-8.", X);
            }
        }

        static byte[] ReadAll (Stream input)
        {
            if (null == input)
                throw new ArgumentNullException ("input");
            if (input.CanSeek)
                input.Position = 0;
            using (var copy = new MemoryStream())
            {
                input.CopyTo (copy);
                return copy.ToArray();
            }
        }

        static uint ReadUInt32LE (byte[] data, int offset)
        {
            if (null == data || offset < 0 || offset > data.Length - 4)
                throw new InvalidDataException ("Incomplete MAP table field.");
            return (uint)data[offset] | ((uint)data[offset + 1] << 8) |
                   ((uint)data[offset + 2] << 16) | ((uint)data[offset + 3] << 24);
        }

        static void WriteUInt32LE (byte[] data, int offset, uint value)
        {
            if (null == data || offset < 0 || offset > data.Length - 4)
                throw new InvalidDataException ("Incomplete MAP output table field.");
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }
    }

    internal enum SilkyMesDialect
    {
        Plus,
        Ai6Win,
    }

    internal enum SilkyMesSpanType
    {
        Name,
        Message,
    }

    internal sealed class SilkyMesSpan
    {
        public int Offset;
        public int Length;
        public SilkyMesSpanType Type;
        public int MessageIndex = -1;
    }

    internal sealed class SilkyMesMessage
    {
        public int Id;
        public bool HasName;
        public string Name;
        public string Text;
    }

    internal sealed class SilkyMesDocument
    {
        public byte[] Original;
        public SilkyMesDialect Dialect;
        public int CodeOffset;
        public Encoding TextEncoding;
        public readonly List<int> LittleEndianAddressOffsets = new List<int>();
        public readonly List<int> BigEndianAddressOffsets = new List<int>();
        public readonly List<SilkyMesSpan> Spans = new List<SilkyMesSpan>();
        public readonly List<SilkyMesMessage> Messages = new List<SilkyMesMessage>();
    }

    internal sealed class SilkyMesScriptData : ScriptData
    {
        public SilkyMesDocument Document;
        public readonly List<SilkyMesMessage> Messages = new List<SilkyMesMessage>();

        public void AddLine (ScriptLine line)
        {
            m_text.Add (line);
        }
    }

    /// <summary>
    /// Read-only preview plus lossless-structure-aware export/import for the
    /// Silky Engine MES bytecode used inside AI6WIN archives.
    /// </summary>
    [Export(typeof(ScriptFormat))]
    public class SilkyMesScriptFormat : ScriptFormat
    {
        const char RubyStartToken = '\uE000';
        const char RubyEndToken = '\uE001';
        const string TextHeader = "; GARbro Silky MES text v1";
        static readonly Encoding Utf8NoBom = new UTF8Encoding (false, true);
        static readonly Encoding Cp932 = Encodings.cp932.WithFatalFallback();

        public override string Tag { get { return "SILKY/MES"; } }
        public override string Description { get { return "Silky Engine MES bytecode script"; } }
        public override uint Signature { get { return 0; } }

        public SilkyMesScriptFormat ()
        {
            Extensions = new[] { "mes" };
        }

        public override bool IsScript (IBinaryStream file)
        {
            long oldPosition = file.Position;
            try
            {
                file.Position = 0;
                ParseDocument (ReadAll (file.AsStream));
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                return false;
            }
            finally
            {
                file.Position = oldPosition;
            }
        }

        public override Stream ConvertFrom (IBinaryStream file)
        {
            long oldPosition = file.Position;
            try
            {
                file.Position = 0;
                var document = ParseDocument (ReadAll (file.AsStream));
                byte[] text = Utf8NoBom.GetBytes (SerializeText (document));
                var withBom = new byte[Utf8NoBom.GetPreamble().Length + text.Length];
                Buffer.BlockCopy (Utf8NoBom.GetPreamble(), 0, withBom, 0, Utf8NoBom.GetPreamble().Length);
                Buffer.BlockCopy (text, 0, withBom, Utf8NoBom.GetPreamble().Length, text.Length);
                return new BinMemoryStream (withBom, file.Name);
            }
            finally
            {
                file.Position = oldPosition;
            }
        }

        public override Stream ConvertBack (IBinaryStream file)
        {
            string textPath = file.Name;
            if (string.IsNullOrEmpty (textPath) || !textPath.EndsWith (".txt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException ("Silky MES import requires an exported .MES.txt file beside its original .MES template.");
            string templatePath = textPath.Substring (0, textPath.Length - 4);
            if (!File.Exists (templatePath))
                throw new FileNotFoundException ("The original MES template is required for safe reassembly.", templatePath);

            long oldPosition = file.Position;
            try
            {
                file.Position = 0;
                string text = ReadUtf8Text (file.AsStream);
                byte[] original = File.ReadAllBytes (templatePath);
                byte[] rebuilt = CompileToBytes (original, text);
                return new BinMemoryStream (rebuilt, templatePath);
            }
            finally
            {
                file.Position = oldPosition;
            }
        }

        public override ScriptData Read (string name, Stream file)
        {
            long oldPosition = file.CanSeek ? file.Position : 0;
            try
            {
                var document = ParseDocument (ReadAll (file));
                var result = new SilkyMesScriptData { Document = document };
                foreach (var message in document.Messages)
                {
                    var copy = new SilkyMesMessage
                    {
                        Id = message.Id,
                        HasName = message.HasName,
                        Name = message.Name,
                        Text = message.Text,
                    };
                    result.Messages.Add (copy);
                    result.AddLine (new ScriptLine { Id = (uint)copy.Id, Text = copy.Text });
                }
                return result;
            }
            finally
            {
                if (file.CanSeek)
                    file.Position = oldPosition;
            }
        }

        public override void Write (Stream file, ScriptData script)
        {
            var data = script as SilkyMesScriptData;
            if (null == data || null == data.Document)
                throw new InvalidDataException ("Script data was not created by the Silky MES reader.");
            var lines = data.TextLines.ToList();
            if (lines.Count != data.Messages.Count)
                throw new InvalidDataException ("MES script line count changed.");
            var messages = new List<SilkyMesMessage> (data.Messages.Count);
            for (int i = 0; i < lines.Count; ++i)
            {
                if (lines[i].Id != (uint)i)
                    throw new InvalidDataException ("MES script line order changed at record " + i + ".");
                var original = data.Messages[i];
                messages.Add (new SilkyMesMessage
                {
                    Id = original.Id,
                    HasName = original.HasName,
                    Name = original.Name,
                    Text = lines[i].Text,
                });
            }
            byte[] rebuilt = CompileDocument (data.Document, messages);
            file.Write (rebuilt, 0, rebuilt.Length);
        }

        internal static byte[] CompileToBytes (byte[] original, string translatedText)
        {
            var document = ParseDocument (original);
            var messages = ParseText (translatedText, document.Messages);
            string normalized = SerializeText (document);
            if (string.Equals (normalized, NormalizeLineEndings (translatedText), StringComparison.Ordinal))
                return (byte[])original.Clone();
            return CompileDocument (document, messages);
        }

        static byte[] ReadAll (Stream input)
        {
            if (null == input)
                throw new ArgumentNullException ("input");
            if (input.CanSeek)
                input.Position = 0;
            using (var copy = new MemoryStream())
            {
                input.CopyTo (copy);
                return copy.ToArray();
            }
        }

        static string ReadUtf8Text (Stream input)
        {
            byte[] bytes = ReadAll (input);
            int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            return Utf8NoBom.GetString (bytes, offset, bytes.Length - offset);
        }

        static string NormalizeLineEndings (string value)
        {
            return (value ?? string.Empty).Replace ("\r\n", "\n").Replace ('\r', '\n');
        }

        static SilkyMesDocument ParseDocument (byte[] data)
        {
            if (null == data || data.Length < 8)
                throw new InvalidDataException ("MES file is too short.");

            uint count = ReadUInt32LE (data, 0);
            if (count == 0 || count > 0x10000)
                throw new InvalidDataException ("Invalid MES message table size.");
            long ai6CodeOffsetLong = 4L + (long)count * 4;
            if (ai6CodeOffsetLong + 5 > data.Length)
                throw new InvalidDataException ("MES message table is outside the file.");
            int ai6CodeOffset = (int)ai6CodeOffsetLong;
            uint firstAddress = ReadUInt32LE (data, 4);
            long firstLineOffset = ai6CodeOffsetLong + firstAddress;
            bool ai6 = firstLineOffset >= 0 && firstLineOffset + 5 <= data.Length &&
                       data[(int)firstLineOffset] == 0x19 && ReadUInt32LE (data, (int)firstLineOffset + 1) == 0;

            var document = new SilkyMesDocument
            {
                Original = data,
                Dialect = ai6 ? SilkyMesDialect.Ai6Win : SilkyMesDialect.Plus,
            };
            uint pointerCount;
            if (ai6)
            {
                document.CodeOffset = ai6CodeOffset;
                pointerCount = count;
                for (uint i = 0; i < pointerCount; ++i)
                    document.LittleEndianAddressOffsets.Add (checked (4 + (int)i * 4));
            }
            else
            {
                uint specialCount = ReadUInt32LE (data, 4);
                if (specialCount > 0x10000 || count + specialCount > 0x20000)
                    throw new InvalidDataException ("Invalid Silky PLUS MES message table size.");
                long codeOffset = 8L + ((long)count + specialCount) * 4;
                if (codeOffset >= data.Length)
                    throw new InvalidDataException ("Silky PLUS MES code section is outside the file.");
                document.CodeOffset = (int)codeOffset;
                pointerCount = count + specialCount;
                for (uint i = 0; i < pointerCount; ++i)
                    document.LittleEndianAddressOffsets.Add (checked (8 + (int)i * 4));
            }

            Disassemble (document);
            AssignMessages (document);
            document.TextEncoding = DetectTextEncoding (document);
            foreach (var message in document.Messages)
            {
                message.Text = DecodeMessage (document, document.Spans.First (s => s.Type == SilkyMesSpanType.Message && s.MessageIndex == message.Id));
                if (message.HasName)
                {
                    var nameSpan = document.Spans.First (s => s.Type == SilkyMesSpanType.Name && s.MessageIndex == message.Id);
                    message.Name = DecodeName (document, nameSpan);
                }
            }
            return document;
        }

        sealed class MesOperand
        {
            public byte ByteValue;
            public int IntValue;
            public int StringOffset;
            public int StringLength;
            public byte[] StringBytes;
        }

        sealed class MesInstruction
        {
            public int Offset;
            public byte Opcode;
            public MesOperand Operand;
        }

        static void Disassemble (SilkyMesDocument document)
        {
            byte[] data = document.Original;
            int position = document.CodeOffset;
            int messageStart = -1;
            bool inRuby = false;
            var stack = new List<MesOperand>();
            int instructionCount = 0;

            while (position < data.Length)
            {
                if (++instructionCount > 1000000)
                    throw new InvalidDataException ("MES instruction count exceeds the safety limit.");
                int instructionOffset = position;
                var instruction = ReadInstruction (document, ref position, true);
                byte opcode = instruction.Opcode;
                byte message1 = 0x0A;
                byte message2 = 0x0B;
                byte escapeOpcode = document.Dialect == SilkyMesDialect.Ai6Win ? (byte)0x1B : (byte)0x1C;
                const byte yieldOpcode = 0x00;
                const byte pushIntOpcode = 0x32;
                const byte pushStringOpcode = 0x33;
                const byte syscallOpcode = 0x18;
                const byte addOpcode = 0x34;
                const byte lineOpcode = 0xFF;

                if (opcode == message1 || opcode == message2)
                {
                    if (messageStart < 0)
                        messageStart = instructionOffset;
                }
                else if (opcode == escapeOpcode)
                {
                    if (instruction.Operand != null &&
                        (instruction.Operand.ByteValue == 0 || instruction.Operand.ByteValue == 1) &&
                        messageStart < 0)
                        messageStart = instructionOffset;
                    if (instruction.Operand != null && instruction.Operand.ByteValue == 1)
                        inRuby = true;
                }
                else if (opcode == yieldOpcode && inRuby)
                {
                    inRuby = false;
                }
                else if (opcode == pushIntOpcode && instructionOffset + 5 < data.Length && data[instructionOffset + 5] == lineOpcode)
                {
                    // The integer immediately followed by a line-number opcode is metadata.
                }
                else if (opcode == lineOpcode || opcode == 0xFC || opcode == 0xFD)
                {
                    // Line numbers and NOPs do not close a message block.
                }
                else
                {
                    if (messageStart >= 0)
                    {
                        document.Spans.Add (new SilkyMesSpan
                        {
                            Offset = messageStart,
                            Length = instructionOffset - messageStart,
                            Type = SilkyMesSpanType.Message,
                        });
                    }
                    messageStart = -1;
                    inRuby = false;
                }

                if (opcode == pushIntOpcode || opcode == pushStringOpcode)
                {
                    if (instruction.Operand != null)
                        stack.Add (instruction.Operand);
                }
                else if (opcode == addOpcode && stack.Count >= 2)
                {
                    MesOperand first = stack[stack.Count - 1];
                    stack.RemoveAt (stack.Count - 1);
                    MesOperand second = stack[stack.Count - 1];
                    stack.RemoveAt (stack.Count - 1);
                    if (first.StringBytes == null && second.StringBytes == null)
                        stack.Add (new MesOperand { IntValue = unchecked (first.IntValue + second.IntValue) });
                }
                else if (opcode == syscallOpcode && stack.Count >= 3)
                {
                    MesOperand functionId = stack[stack.Count - 1]; stack.RemoveAt (stack.Count - 1);
                    MesOperand executionId = stack[stack.Count - 1]; stack.RemoveAt (stack.Count - 1);
                    MesOperand name = stack[stack.Count - 1]; stack.RemoveAt (stack.Count - 1);
                    int expectedFunction = document.Dialect == SilkyMesDialect.Ai6Win ? 31 : 29;
                    bool matchingExecution = document.Dialect == SilkyMesDialect.Ai6Win
                        ? executionId.IntValue == 15
                        : executionId.IntValue == 11 || executionId.IntValue == 15;
                    if (name.StringBytes != null && functionId.IntValue == expectedFunction && matchingExecution && name.StringOffset > 0)
                    {
                        document.Spans.Add (new SilkyMesSpan
                        {
                            Offset = name.StringOffset - 1,
                            Length = name.StringLength + 1,
                            Type = SilkyMesSpanType.Name,
                        });
                    }
                    stack.Clear();
                }
                else
                {
                    stack.Clear();
                }
            }

            document.Spans.Sort ((a, b) => a.Offset.CompareTo (b.Offset));
            int previousEnd = -1;
            foreach (var span in document.Spans)
            {
                if (span.Offset < 0 || span.Length <= 0 || span.Offset > data.Length - span.Length)
                    throw new InvalidDataException ("MES text span is outside the script.");
                if (span.Offset < previousEnd)
                    throw new InvalidDataException ("MES text spans overlap; safe editing is not possible.");
                previousEnd = span.Offset + span.Length;
            }
        }

        static MesInstruction ReadInstruction (SilkyMesDocument document, ref int position, bool collectAddresses)
        {
            byte[] data = document.Original;
            if (position < 0 || position >= data.Length)
                throw new EndOfStreamException();
            int start = position;
            byte opcode = data[position++];
            char operandKind = GetOperandKind (document.Dialect, opcode);
            MesOperand operand = null;
            if (operandKind == 'S' || operandKind == 'T')
            {
                int stringStart = position;
                while (position < data.Length && data[position] != 0)
                    ++position;
                if (position >= data.Length)
                    throw new InvalidDataException ("MES string operand is not terminated.");
                int length = position - stringStart + 1;
                operand = new MesOperand
                {
                    StringOffset = stringStart,
                    StringLength = length,
                    StringBytes = new byte[length - 1],
                };
                Buffer.BlockCopy (data, stringStart, operand.StringBytes, 0, length - 1);
                ++position;
            }
            else if (operandKind == 'B')
            {
                if (position >= data.Length)
                    throw new EndOfStreamException();
                operand = new MesOperand { ByteValue = data[position++] };
            }
            else if (operandKind == 'I' || operandKind == 'A')
            {
                if (position > data.Length - 4)
                    throw new EndOfStreamException();
                if (operandKind == 'A' && collectAddresses)
                    document.BigEndianAddressOffsets.Add (position);
                operand = new MesOperand { IntValue = unchecked ((int)ReadUInt32BE (data, position)) };
                position += 4;
            }
            return new MesInstruction { Offset = start, Opcode = opcode, Operand = operand };
        }

        static char GetOperandKind (SilkyMesDialect dialect, byte opcode)
        {
            if (opcode == 0x0A || opcode == 0x33)
                return 'S';
            if (opcode == 0x0B)
                return dialect == SilkyMesDialect.Ai6Win ? 'S' : 'T';
            if (opcode == 0x19 || (dialect == SilkyMesDialect.Plus && opcode == 0x1A))
                return 'I';
            if (opcode == 0x14 || opcode == 0x15 || opcode == 0x16)
                return 'A';
            if (dialect == SilkyMesDialect.Ai6Win)
            {
                if (opcode == 0x1A) return 'A';
                if (opcode == 0x1B) return 'B';
            }
            else
            {
                if (opcode == 0x1B) return 'A';
                if (opcode == 0x1C) return 'B';
            }
            if (opcode == 0x32)
                return 'I';
            return '\0';
        }

        static void AssignMessages (SilkyMesDocument document)
        {
            SilkyMesSpan pendingName = null;
            foreach (var span in document.Spans)
            {
                if (span.Type == SilkyMesSpanType.Name)
                {
                    pendingName = span;
                }
                else
                {
                    int id = document.Messages.Count;
                    span.MessageIndex = id;
                    bool hasName = null != pendingName;
                    if (hasName)
                        pendingName.MessageIndex = id;
                    document.Messages.Add (new SilkyMesMessage
                    {
                        Id = id,
                        HasName = hasName,
                        Name = null,
                        Text = string.Empty,
                    });
                    pendingName = null;
                }
            }
        }

        static Encoding DetectTextEncoding (SilkyMesDocument document)
        {
            var utf8 = new UTF8Encoding (false, true);
            bool foundNonAscii = false;
            foreach (var span in document.Spans)
            {
                IEnumerable<byte[]> parts;
                if (span.Type == SilkyMesSpanType.Message)
                    parts = GetMessageByteParts (document, span);
                else
                    parts = GetNameByteParts (document, span);
                foreach (byte[] part in parts)
                {
                    for (int i = 0; i < part.Length; ++i)
                        foundNonAscii |= part[i] >= 0x80;
                    try
                    {
                        utf8.GetString (part);
                    }
                    catch (DecoderFallbackException)
                    {
                        return Cp932;
                    }
                }
            }
            return foundNonAscii ? (Encoding)utf8 : Cp932;
        }

        static IEnumerable<byte[]> GetMessageByteParts (SilkyMesDocument document, SilkyMesSpan span)
        {
            int position = span.Offset;
            int end = span.Offset + span.Length;
            while (position < end)
            {
                var instruction = ReadInstruction (document, ref position, false);
                byte opcode = instruction.Opcode;
                if (instruction.Operand == null || instruction.Operand.StringBytes == null)
                    continue;
                if (opcode == 0x33 || opcode == 0x0B ||
                    (opcode == 0x0A && (document.Dialect == SilkyMesDialect.Ai6Win)))
                    yield return instruction.Operand.StringBytes;
                else if (opcode == 0x0A && document.Dialect == SilkyMesDialect.Plus)
                    yield return DecodeObfuscated (instruction.Operand.StringBytes);
            }
        }

        static IEnumerable<byte[]> GetNameByteParts (SilkyMesDocument document, SilkyMesSpan span)
        {
            int position = span.Offset;
            var instruction = ReadInstruction (document, ref position, false);
            if (instruction.Opcode != 0x33 || null == instruction.Operand || null == instruction.Operand.StringBytes)
                throw new InvalidDataException ("MES character-name instruction is invalid.");
            yield return instruction.Operand.StringBytes;
        }

        static string DecodeName (SilkyMesDocument document, SilkyMesSpan span)
        {
            int position = span.Offset;
            var instruction = ReadInstruction (document, ref position, false);
            if (instruction.Opcode != 0x33 || null == instruction.Operand || null == instruction.Operand.StringBytes)
                throw new InvalidDataException ("MES character-name instruction is invalid.");
            return document.TextEncoding.GetString (instruction.Operand.StringBytes);
        }

        static string DecodeMessage (SilkyMesDocument document, SilkyMesSpan span)
        {
            int position = span.Offset;
            int end = span.Offset + span.Length;
            bool inRuby = false;
            var result = new StringBuilder();
            while (position < end)
            {
                var instruction = ReadInstruction (document, ref position, false);
                byte opcode = instruction.Opcode;
                if (instruction.Operand != null && instruction.Operand.StringBytes != null)
                {
                    if (opcode == 0x33 || opcode == 0x0B ||
                        (opcode == 0x0A && document.Dialect == SilkyMesDialect.Ai6Win))
                        result.Append (document.TextEncoding.GetString (instruction.Operand.StringBytes));
                    else if (opcode == 0x0A && document.Dialect == SilkyMesDialect.Plus)
                        result.Append (document.TextEncoding.GetString (DecodeObfuscated (instruction.Operand.StringBytes)));
                }
                else if (opcode == (document.Dialect == SilkyMesDialect.Ai6Win ? 0x1B : 0x1C))
                {
                    if (instruction.Operand == null)
                        throw new InvalidDataException ("MES escape instruction has no operand.");
                    if (instruction.Operand.ByteValue == 0)
                    {
                        if (inRuby)
                            throw new InvalidDataException ("MES newline inside a ruby annotation is not supported.");
                        result.Append ('\n');
                    }
                    else if (instruction.Operand.ByteValue == 1)
                    {
                        if (inRuby)
                            throw new InvalidDataException ("Nested MES ruby annotations are not supported.");
                        result.Append (RubyStartToken);
                        inRuby = true;
                    }
                    else
                        throw new InvalidDataException ("Unknown Silky MES escape sequence: " + instruction.Operand.ByteValue);
                }
                else if (opcode == 0x00 && inRuby)
                {
                    result.Append (RubyEndToken);
                    inRuby = false;
                }
            }
            return result.ToString();
        }

        static byte[] DecodeObfuscated (byte[] encoded)
        {
            var result = new List<byte> (encoded.Length * 2);
            int position = 0;
            while (position < encoded.Length)
            {
                byte value = encoded[position++];
                if ((value >= 0x81 && value <= 0xA0) || (value >= 0xE0 && value <= 0xF0))
                {
                    if (position >= encoded.Length)
                        throw new InvalidDataException ("Incomplete obfuscated MES character.");
                    result.Add (value);
                    result.Add (encoded[position++]);
                }
                else
                {
                    int decoded = value - 0x7D62;
                    result.Add (unchecked ((byte)(decoded >> 8)));
                    result.Add (unchecked ((byte)decoded));
                }
            }
            return result.ToArray();
        }

        static string SerializeText (SilkyMesDocument document)
        {
            var output = new StringBuilder();
            output.Append (TextHeader).Append ('\n');
            output.Append ("; Dialect=").Append (document.Dialect.ToString()).Append ('\n');
            output.Append ("; Encoding=").Append (document.TextEncoding.WebName).Append ('\n');
            foreach (var message in document.Messages)
            {
                output.Append ('[').Append (message.Id.ToString ("D6")).Append ("]\n");
                output.Append ("N=");
                if (!message.HasName)
                    output.Append ('-');
                else
                    output.Append ('+').Append (EscapeField (message.Name ?? string.Empty));
                output.Append ('\n');
                output.Append ("T=").Append (EscapeMessage (message.Text ?? string.Empty)).Append ('\n');
            }
            return output.ToString();
        }

        static string EscapeField (string value)
        {
            return (value ?? string.Empty).Replace ("\\", "\\\\").Replace ("\r", "\\r").Replace ("\n", "\\n")
                .Replace ("\t", "\\t").Replace ("[", "\\[").Replace ("]", "\\]");
        }

        static string EscapeMessage (string value)
        {
            var result = new StringBuilder();
            foreach (char c in value ?? string.Empty)
            {
                if (c == RubyStartToken)
                    result.Append ('[');
                else if (c == RubyEndToken)
                    result.Append (']');
                else if (c == '\\')
                    result.Append ("\\\\");
                else if (c == '\r')
                    result.Append ("\\r");
                else if (c == '\n')
                    result.Append ("\\n");
                else if (c == '\t')
                    result.Append ("\\t");
                else if (c == '[')
                    result.Append ("\\[");
                else if (c == ']')
                    result.Append ("\\]");
                else
                    result.Append (c);
            }
            return result.ToString();
        }

        static List<SilkyMesMessage> ParseText (string text, IList<SilkyMesMessage> originalMessages)
        {
            string normalized = NormalizeLineEndings (text);
            var result = new List<SilkyMesMessage>();
            int expectedId = 0;
            using (var reader = new StringReader (normalized))
            {
                string line;
                bool headerFound = false;
                SilkyMesMessage current = null;
                bool nameRead = false;
                bool textRead = false;
                while (null != (line = reader.ReadLine()))
                {
                    if (line.Length == 0 || line.StartsWith (";", StringComparison.Ordinal))
                        continue;
                    if (line.Length >= 3 && line[0] == '[' && line[line.Length - 1] == ']')
                    {
                        if (null != current && (!nameRead || !textRead))
                            throw new InvalidDataException ("A MES text record is missing its N= or T= field.");
                        int id;
                        if (!int.TryParse (line.Substring (1, line.Length - 2), out id) || id != expectedId)
                            throw new InvalidDataException ("MES text records must remain in their original numeric order.");
                        current = new SilkyMesMessage { Id = id };
                        result.Add (current);
                        ++expectedId;
                        nameRead = textRead = false;
                        headerFound = true;
                    }
                    else if (null != current && line.StartsWith ("N=", StringComparison.Ordinal))
                    {
                        if (nameRead)
                            throw new InvalidDataException ("Duplicate N= field in MES text record.");
                        string value = line.Substring (2);
                        if (value == "-")
                        {
                            current.HasName = false;
                            current.Name = null;
                        }
                        else if (value.StartsWith ("+", StringComparison.Ordinal))
                        {
                            current.HasName = true;
                            current.Name = UnescapeField (value.Substring (1));
                        }
                        else
                        {
                            throw new InvalidDataException ("Invalid N= field in MES text record.");
                        }
                        nameRead = true;
                    }
                    else if (null != current && line.StartsWith ("T=", StringComparison.Ordinal))
                    {
                        if (textRead)
                            throw new InvalidDataException ("Duplicate T= field in MES text record.");
                        current.Text = UnescapeMessage (line.Substring (2));
                        textRead = true;
                    }
                    else if (!headerFound && line == TextHeader)
                    {
                        headerFound = true;
                    }
                    else
                    {
                        throw new InvalidDataException ("Unrecognized MES translation line: " + line);
                    }
                }
                if (null != current && (!nameRead || !textRead))
                    throw new InvalidDataException ("The final MES text record is missing its N= or T= field.");
            }

            if (result.Count != originalMessages.Count)
                throw new InvalidDataException ("MES message count changed. Expected " + originalMessages.Count + ", got " + result.Count + ".");
            for (int i = 0; i < result.Count; ++i)
            {
                if (result[i].HasName != originalMessages[i].HasName)
                    throw new InvalidDataException ("MES record " + i + " changed whether a character-name field exists.");
            }
            return result;
        }

        static string UnescapeField (string value)
        {
            return Unescape (value, false);
        }

        static string UnescapeMessage (string value)
        {
            return Unescape (value, true);
        }

        static string Unescape (string value, bool allowRuby)
        {
            var result = new StringBuilder();
            for (int i = 0; i < value.Length; ++i)
            {
                char c = value[i];
                if (allowRuby && c == '[')
                {
                    result.Append (RubyStartToken);
                    continue;
                }
                if (allowRuby && c == ']')
                {
                    result.Append (RubyEndToken);
                    continue;
                }
                if (c != '\\' || i + 1 >= value.Length)
                {
                    result.Append (c);
                    continue;
                }
                char next = value[i + 1];
                switch (next)
                {
                case '\\': result.Append ('\\'); ++i; break;
                case 'n': result.Append ('\n'); ++i; break;
                case 'r': result.Append ('\r'); ++i; break;
                case 't': result.Append ('\t'); ++i; break;
                case '[': result.Append ('['); ++i; break;
                case ']': result.Append (']'); ++i; break;
                default: result.Append ('\\'); break;
                }
            }
            return result.ToString();
        }

        static byte[] CompileDocument (SilkyMesDocument document, IList<SilkyMesMessage> messages)
        {
            if (messages.Count != document.Messages.Count)
                throw new InvalidDataException ("MES message count does not match the original script.");
            var replacements = new List<MesReplacement>();
            foreach (var span in document.Spans)
            {
                if (span.MessageIndex < 0 || span.MessageIndex >= messages.Count)
                    continue;
                SilkyMesMessage message = messages[span.MessageIndex];
                byte[] replacement = span.Type == SilkyMesSpanType.Name
                    ? BuildName (message.Name ?? string.Empty, document.TextEncoding)
                    : BuildMessage (message.Text ?? string.Empty, document.Dialect, document.TextEncoding);
                replacements.Add (new MesReplacement { Offset = span.Offset, Length = span.Length, Data = replacement });
            }

            replacements.Sort ((a, b) => a.Offset.CompareTo (b.Offset));
            int previousEnd = -1;
            foreach (var replacement in replacements)
            {
                if (replacement.Offset < previousEnd || replacement.Offset < 0 ||
                    replacement.Length < 0 || replacement.Offset > document.Original.Length - replacement.Length)
                    throw new InvalidDataException ("MES replacement spans overlap or exceed the original file.");
                previousEnd = replacement.Offset + replacement.Length;
            }

            using (var output = new MemoryStream (document.Original.Length))
            {
                int sourcePosition = 0;
                foreach (var replacement in replacements)
                {
                    int copyLength = replacement.Offset - sourcePosition;
                    if (copyLength > 0)
                        output.Write (document.Original, sourcePosition, copyLength);
                    output.Write (replacement.Data, 0, replacement.Data.Length);
                    sourcePosition = replacement.Offset + replacement.Length;
                }
                if (sourcePosition < document.Original.Length)
                    output.Write (document.Original, sourcePosition, document.Original.Length - sourcePosition);

                byte[] rebuilt = output.ToArray();
                foreach (int addressOffset in document.LittleEndianAddressOffsets)
                {
                    uint oldRelative = ReadUInt32LE (document.Original, addressOffset);
                    long oldTarget = (long)document.CodeOffset + oldRelative;
                    long newTarget = MapOffset (oldTarget, replacements);
                    long newRelative = newTarget - document.CodeOffset;
                    if (newRelative < 0 || newRelative > uint.MaxValue)
                        throw new InvalidDataException ("MES little-endian code pointer overflowed during reassembly.");
                    int newFieldOffset = checked ((int)MapOffset (addressOffset, replacements));
                    WriteUInt32LE (rebuilt, newFieldOffset, (uint)newRelative);
                }
                foreach (int addressOffset in document.BigEndianAddressOffsets)
                {
                    uint oldRelative = ReadUInt32BE (document.Original, addressOffset);
                    long oldTarget = (long)document.CodeOffset + oldRelative;
                    long newTarget = MapOffset (oldTarget, replacements);
                    long newRelative = newTarget - document.CodeOffset;
                    if (newRelative < 0 || newRelative > uint.MaxValue)
                        throw new InvalidDataException ("MES big-endian code pointer overflowed during reassembly.");
                    int newFieldOffset = checked ((int)MapOffset (addressOffset, replacements));
                    WriteUInt32BE (rebuilt, newFieldOffset, (uint)newRelative);
                }

                // Re-parse the generated binary before it is accepted for ARC packing.
                SilkyMesDocument verified = ParseDocument (rebuilt);
                if (verified.Messages.Count != messages.Count)
                    throw new InvalidDataException ("Rebuilt MES failed message-count verification.");
                for (int i = 0; i < messages.Count; ++i)
                {
                    if (!string.Equals (verified.Messages[i].Text, messages[i].Text, StringComparison.Ordinal) ||
                        verified.Messages[i].HasName != messages[i].HasName ||
                        (messages[i].HasName && !string.Equals (verified.Messages[i].Name, messages[i].Name, StringComparison.Ordinal)))
                        throw new InvalidDataException ("Rebuilt MES text verification failed at message " + i + ".");
                }
                return rebuilt;
            }
        }

        sealed class MesReplacement
        {
            public int Offset;
            public int Length;
            public byte[] Data;
        }

        static long MapOffset (long originalOffset, IList<MesReplacement> replacements)
        {
            long delta = 0;
            foreach (var replacement in replacements)
            {
                long end = (long)replacement.Offset + replacement.Length;
                if (originalOffset >= end)
                    delta += replacement.Data.Length - replacement.Length;
                else if (originalOffset >= replacement.Offset)
                    return replacement.Offset + delta;
                else
                    break;
            }
            return originalOffset + delta;
        }

        static byte[] BuildName (string name, Encoding encoding)
        {
            byte[] encoded = encoding.GetBytes (name ?? string.Empty);
            var result = new byte[1 + encoded.Length + 1];
            result[0] = 0x33;
            Buffer.BlockCopy (encoded, 0, result, 1, encoded.Length);
            result[result.Length - 1] = 0;
            return result;
        }

        static byte[] BuildMessage (string text, SilkyMesDialect dialect, Encoding encoding)
        {
            var output = new MemoryStream();
            byte escapeOpcode = dialect == SilkyMesDialect.Ai6Win ? (byte)0x1B : (byte)0x1C;
            const byte messageOpcode = 0x0B;
            const byte yieldOpcode = 0x00;
            bool normalText = false;
            bool inRuby = false;
            var segment = new StringBuilder();

            Action flushText = () =>
            {
                if (segment.Length == 0)
                    return;
                if (!normalText && !inRuby)
                {
                    output.WriteByte (messageOpcode);
                    normalText = true;
                }
                byte[] bytes = encoding.GetBytes (segment.ToString());
                output.Write (bytes, 0, bytes.Length);
                segment.Length = 0;
            };
            Action closeText = () =>
            {
                if (normalText)
                {
                    output.WriteByte (0);
                    normalText = false;
                }
            };

            foreach (char c in text ?? string.Empty)
            {
                if (c == RubyStartToken)
                {
                    if (inRuby)
                        throw new InvalidDataException ("Nested ruby markers are not supported in Silky MES.");
                    flushText();
                    closeText();
                    output.WriteByte (escapeOpcode);
                    output.WriteByte (1);
                    output.WriteByte (messageOpcode);
                    inRuby = true;
                }
                else if (c == RubyEndToken)
                {
                    if (!inRuby)
                        throw new InvalidDataException ("Unmatched ruby-end marker in Silky MES text.");
                    flushText();
                    output.WriteByte (0);
                    output.WriteByte (yieldOpcode);
                    inRuby = false;
                }
                else if (c == '\n' || c == '\r')
                {
                    if (inRuby)
                        throw new InvalidDataException ("Newlines inside ruby annotations are not supported.");
                    flushText();
                    closeText();
                    output.WriteByte (escapeOpcode);
                    output.WriteByte (0);
                }
                else
                {
                    segment.Append (c);
                }
            }
            if (inRuby)
            {
                flushText();
                output.WriteByte (0);
                output.WriteByte (yieldOpcode);
            }
            else
            {
                flushText();
                closeText();
            }
            if (output.Length == 0)
            {
                output.WriteByte (messageOpcode);
                output.WriteByte (0);
            }
            return output.ToArray();
        }

        static uint ReadUInt32LE (byte[] data, int offset)
        {
            if (offset < 0 || offset > data.Length - 4)
                throw new EndOfStreamException();
            return (uint)data[offset] | ((uint)data[offset + 1] << 8) |
                   ((uint)data[offset + 2] << 16) | ((uint)data[offset + 3] << 24);
        }

        static uint ReadUInt32BE (byte[] data, int offset)
        {
            if (offset < 0 || offset > data.Length - 4)
                throw new EndOfStreamException();
            return ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16) |
                   ((uint)data[offset + 2] << 8) | data[offset + 3];
        }

        static void WriteUInt32LE (byte[] data, int offset, uint value)
        {
            if (offset < 0 || offset > data.Length - 4)
                throw new EndOfStreamException();
            data[offset] = (byte)value;
            data[offset + 1] = (byte)(value >> 8);
            data[offset + 2] = (byte)(value >> 16);
            data[offset + 3] = (byte)(value >> 24);
        }

        static void WriteUInt32BE (byte[] data, int offset, uint value)
        {
            if (offset < 0 || offset > data.Length - 4)
                throw new EndOfStreamException();
            data[offset] = (byte)(value >> 24);
            data[offset + 1] = (byte)(value >> 16);
            data[offset + 2] = (byte)(value >> 8);
            data[offset + 3] = (byte)value;
        }
    }
}
