//! \file       ImagePreview.cs
//! \date       Sun Jul 06 06:34:56 2014
//! \brief      preview images.
//
// Copyright (C) 2014-2018 by morkt
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.
//

using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GARbro.GUI.Strings;
using GARbro.GUI.Properties;
using GameRes;
using System.Text;
using System.Windows.Documents;
using System.Windows.Media;
using System.Globalization;

namespace GARbro.GUI
{
    public partial class MainWindow : Window
    {
        private readonly BackgroundWorker   m_preview_worker = new BackgroundWorker();
        private PreviewFile                 m_current_preview = new PreviewFile();
        private bool                        m_preview_pending = false;

        private UIElement m_active_viewer;
        public UIElement ActiveViewer
        {
            get { return m_active_viewer;  }
            set
            {
                if (value == m_active_viewer)
                    return;
                m_active_viewer = value;
                m_active_viewer.Visibility = Visibility.Visible;
                bool exists = false;
                foreach (UIElement c in PreviewPane.Children)
                {
                    if (c != m_active_viewer)
                        c.Visibility = Visibility.Collapsed;
                    else
                        exists = true;
                }
                if (!exists)
                    PreviewPane.Children.Add (m_active_viewer);
            }
        }

        class PreviewFile
        {
            public IEnumerable<string> Path { get; set; }
            public string Name { get; set; }
            public Entry Entry { get; set; }

            public bool IsEqual (IEnumerable<string> path, Entry entry)
            {
                return Path != null && path.SequenceEqual (Path) && Entry == entry;
            }
        }

        private void InitPreviewPane ()
        {
            m_preview_worker.DoWork += (s, e) => LoadPreviewImage (e.Argument as PreviewFile);
            m_preview_worker.RunWorkerCompleted += (s, e) => {
                if (m_preview_pending)
                    RefreshPreviewPane();
            };
            ActiveViewer = ImageView;
            TextView.IsWordWrapEnabled = true;
        }

        private IEnumerable<Encoding> m_encoding_list = GetEncodingList();
        public IEnumerable<Encoding> TextEncodings { get { return m_encoding_list; } }

        internal static IEnumerable<Encoding> GetEncodingList (bool exclude_utf16 = false)
        {
            var list = new HashSet<Encoding>();
            try
            {
                list.Add(Encoding.Default);
                var oem = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
                list.Add(Encoding.GetEncoding(oem));
            }
            catch (Exception X)
            {
                if (X is ArgumentException || X is NotSupportedException)
                    list.Add(Encoding.GetEncoding(20127)); //default to US-ASCII
                else
                    throw;
            }
            list.Add (Encoding.GetEncoding (932));
            list.Add (Encoding.GetEncoding (936));
            list.Add (Encoding.UTF8);
            if (!exclude_utf16)
            {
                list.Add (Encoding.Unicode);
                list.Add (Encoding.BigEndianUnicode);
            }
            return list;
        }

        private void OnEncodingSelect (object sender, SelectionChangedEventArgs e)
        {
            var enc = this.EncodingChoice.SelectedItem as Encoding;
            if (null == enc || null == CurrentTextInput)
                return;
            TextView.CurrentEncoding = enc;
        }

        /// <summary>
        /// Display entry in preview panel
        /// </summary>
        private void PreviewEntry (Entry entry)
        {
            if (m_current_preview.IsEqual (ViewModel.Path, entry))
                return;
            UpdatePreviewPane (entry);
        }

        void RefreshPreviewPane ()
        {
            m_preview_pending = false;
            var current = CurrentDirectory.SelectedItem as EntryViewModel;
            if (null != current)
                UpdatePreviewPane (current.Source);
            else
                ResetPreviewPane();
        }

        void ResetPreviewPane ()
        {
            ActiveViewer = ImageView;
            ImageCanvas.Source = null;
            TextView.Clear();
            CurrentTextInput = null;
        }

        static bool IsSilkyDataEntry (Entry entry)
        {
            string extension = Path.GetExtension (entry.Name).ToLowerInvariant();
            return (extension == ".map" || extension == ".hlg" || extension == ".area")
                && entry.Size <= 0x100000;
        }

        bool IsPreviewPossible (Entry entry)
        {
            bool isMes = ".mes" == Path.GetExtension (entry.Name).ToLowerInvariant()
                && entry.Size <= 0xFFFFFF;
            return "image" == entry.Type || "script" == entry.Type || isMes || IsSilkyDataEntry (entry)
                || (string.IsNullOrEmpty (entry.Type) && entry.Size < 0x100000);
        }

        void UpdatePreviewPane (Entry entry)
        {
            SetStatusText ("");
            var vm = ViewModel;
            m_current_preview = new PreviewFile { Path = vm.Path, Name = entry.Name, Entry = entry };
            if (!IsPreviewPossible (entry))
            {
                ResetPreviewPane();
                return;
            }
            if (IsSilkyDataEntry (entry) || "image" != entry.Type)
                LoadPreviewText (m_current_preview);
            else if (!m_preview_worker.IsBusy)
                m_preview_worker.RunWorkerAsync (m_current_preview);
            else
                m_preview_pending = true;
        }

        private Stream m_current_text;
        private Stream CurrentTextInput
        {
            get { return m_current_text; }
            set
            {
                if (value == m_current_text)
                    return;
                if (null != m_current_text)
                    m_current_text.Dispose();
                m_current_text = value;
            }
        }

        void LoadPreviewText (PreviewFile preview)
        {
            Stream file = null;
            IBinaryStream binary = null;
            try
            {
                binary = VFS.OpenBinaryStream (preview.Entry);
                string extension = Path.GetExtension (preview.Entry.Name).ToLowerInvariant();
                bool isMes = ".mes" == extension;
                if (isMes)
                {
                    // A zero-message MES is a code/resource loader, not a dialogue
                    // script. Show a read-only disassembly here; do not route it
                    // through the N=/T= translator or create a translation sidecar.
                    file = SilkyMesCodePreview.TryCreate (binary);
                    if (null != file)
                        EncodingChoice.SelectedItem = Encoding.UTF8;
                    else
                    {
                        var script = ScriptFormat.FindFormat (binary);
                        if (null != script && "SILKY/MES" == script.Tag)
                        {
                            file = script.ConvertFrom (binary);
                            EncodingChoice.SelectedItem = Encoding.UTF8;
                        }
                    }
                }
                else if (extension == ".map" || extension == ".hlg" || extension == ".area")
                {
                    // Silky data.arc resources are binary tables, not plain text.
                    // Decode only formats whose structures are validated below;
                    // this is a read-only preview and does not change extraction.
                    file = SilkyDataFilePreview.TryCreate (binary, extension);
                    if (null != file)
                        EncodingChoice.SelectedItem = Encoding.UTF8;
                }
                if (null == file)
                {
                    binary.Position = 0;
                    file = binary.AsStream;
                    binary = null; // The stream now owns the binary input.
                    if (!TextView.IsTextFile (file))
                    {
                        ResetPreviewPane();
                        return;
                    }
                    var enc = EncodingChoice.SelectedItem as Encoding;
                    if (null == enc)
                    {
                        enc = TextView.GuessEncoding (file);
                        EncodingChoice.SelectedItem = enc;
                    }
                }
                var selectedEncoding = EncodingChoice.SelectedItem as Encoding;
                if (null == selectedEncoding)
                    selectedEncoding = Encoding.UTF8;
                TextView.DisplayStream (file, selectedEncoding);
                ActiveViewer = TextView;
                CurrentTextInput = file;
                file = null;
            }
            catch (Exception X)
            {
                ResetPreviewPane();
                SetStatusText (X.Message);
            }
            finally
            {
                if (file != null)
                    file.Dispose();
                if (binary != null)
                    binary.Dispose();
            }
        }

        void LoadPreviewImage (PreviewFile preview)
        {
            try
            {
                using (var data = VFS.OpenImage (preview.Entry))
                {
                    SetPreviewImage (preview, data.Image.Bitmap, data.SourceFormat);
                }
            }
            catch (Exception X)
            {
                Dispatcher.Invoke (ResetPreviewPane);
                SetStatusText (X.Message);
            }
        }

        void SetPreviewImage (PreviewFile preview, BitmapSource bitmap, ImageFormat format)
        {
            if (bitmap.DpiX != Desktop.DpiX || bitmap.DpiY != Desktop.DpiY)
            {
                int stride = bitmap.PixelWidth * ((bitmap.Format.BitsPerPixel + 7) / 8);
                var pixels = new byte[stride*bitmap.PixelHeight];
                bitmap.CopyPixels (pixels, stride, 0);
                var fixed_bitmap = BitmapSource.Create (bitmap.PixelWidth, bitmap.PixelHeight,
                    Desktop.DpiX, Desktop.DpiY, bitmap.Format, bitmap.Palette, pixels, stride);
                bitmap = fixed_bitmap;
            }
            if (!bitmap.IsFrozen)
                bitmap.Freeze();
            Dispatcher.Invoke (() =>
            {
                if (m_current_preview == preview) // compare by reference
                {
                    ActiveViewer = ImageView;
                    ImageCanvas.Source = bitmap;
                    ApplyDownScaleSetting();
                    SetStatusText (string.Format (guiStrings.MsgImageSize, bitmap.PixelWidth,
                                                  bitmap.PixelHeight, bitmap.Format.BitsPerPixel, format?.Tag ?? "?"));
                }
            });
        }

        /// <summary>
        /// Fit window size to image.
        /// </summary>
        private void FitWindowExec (object sender, ExecutedRoutedEventArgs e)
        {
            var image = ImageCanvas.Source;
            if (null == image)
                return;
            var width = image.Width + Settings.Default.lvPanelWidth.Value + 1;
            var height = image.Height;
            width = Math.Max (ContentGrid.ActualWidth, width);
            height = Math.Max (ContentGrid.ActualHeight, height);
            if (width > ContentGrid.ActualWidth || height > ContentGrid.ActualHeight)
            {
                ContentGrid.Width = width;
                ContentGrid.Height = height;
                this.SizeToContent = SizeToContent.WidthAndHeight;
                Dispatcher.InvokeAsync (() => {
                    this.SizeToContent = SizeToContent.Manual;
                    ContentGrid.Width = double.NaN;
                    ContentGrid.Height = double.NaN;
                }, DispatcherPriority.ContextIdle);
            }
        }

        private void SetImageScaleMode (bool scale)
        {
            if (scale)
            {
                ImageCanvas.Stretch = Stretch.Uniform;
                RenderOptions.SetBitmapScalingMode (ImageCanvas, BitmapScalingMode.HighQuality);
                ImageView.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                ImageView.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            }
            else
            {
                ImageCanvas.Stretch = Stretch.None;
                RenderOptions.SetBitmapScalingMode (ImageCanvas, BitmapScalingMode.NearestNeighbor);
                ImageView.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                ImageView.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            }
        }

        private void ApplyDownScaleSetting ()
        {
            bool image_need_scale = DownScaleImage.Get<bool>();
            if (image_need_scale && ImageCanvas.Source != null)
            {
                var image = ImageCanvas.Source;
                image_need_scale = image.Width > ImageView.ActualWidth || image.Height > ImageView.ActualHeight;
            }
            SetImageScaleMode (image_need_scale);
        }

        private void PreviewSizeChanged (object sender, SizeChangedEventArgs e)
        {
            var image = ImageCanvas.Source;
            if (null == image || !DownScaleImage.Get<bool>())
                return;
            SetImageScaleMode (image.Width > e.NewSize.Width || image.Height > e.NewSize.Height);
        }
    }

    /// <summary>
    /// Read-only best-effort disassembly for Silky MES files whose message
    /// count is zero. A zero-message header does not identify the dialect, so
    /// AI6WIN v0, AI6WIN v1 and PLUS are displayed as separate candidates.
    /// This helper is deliberately confined to the preview path: it does not
    /// participate in ScriptFormat detection, extraction sidecars or reassembly.
    /// </summary>
    internal static class SilkyMesCodePreview
    {
        const int MaxPreviewBytes = 0xFFFFFF;
        const int MaxInstructions = 20000;
        const int MaxStringBytes = 0x100000;
        static readonly Encoding Cp932 = Encoding.GetEncoding (932);
        static readonly Encoding Utf8NoBom = new UTF8Encoding (false, true);

        enum CandidateDialect
        {
            Ai6WinV0,
            Ai6WinV1,
            Plus,
        }

        sealed class CandidateResult
        {
            public string Title;
            public int CodeOffset;
            public int InstructionCount;
            public int KnownInstructionCount;
            public int StringCount;
            public int PushStringCount;
            public bool IsComplete = true;
            public string Error;
            public string Listing;
        }

        sealed class OperandInfo
        {
            public int End;
            public char Kind;
            public uint UIntValue;
            public byte ByteValue;
            public byte[] StringBytes;
        }

        internal static Stream TryCreate (IBinaryStream binary)
        {
            if (null == binary)
                return null;
            Stream input = binary.AsStream;
            if (null == input || !input.CanSeek || input.Length < 9 || input.Length > MaxPreviewBytes)
                return null;

            long oldPosition = input.Position;
            try
            {
                input.Position = 0;
                var header = new byte[8];
                if (input.Read (header, 0, header.Length) != header.Length || ReadUInt32LE (header, 0) != 0)
                    return null;

                input.Position = 0;
                byte[] data;
                using (var copy = new MemoryStream())
                {
                    input.CopyTo (copy);
                    data = copy.ToArray();
                }
                if (data.Length < 9 || ReadUInt32LE (data, 0) != 0)
                    return null;

                // AI6WIN stores only the message-count DWORD, so code may start
                // at 0x04. PLUS has a second special-count DWORD and starts at
                // 0x08 when that count is zero. Neither can be proven from a
                // zero-message header, therefore both positions are tested.
                CandidateResult ai6V0 = Disassemble (data, 4, CandidateDialect.Ai6WinV0);
                CandidateResult ai6V1 = Disassemble (data, 4, CandidateDialect.Ai6WinV1);
                CandidateResult plus = ReadUInt32LE (data, 4) == 0
                    ? Disassemble (data, 8, CandidateDialect.Plus) : null;

                if (!IsPlausible (ai6V0) && !IsPlausible (ai6V1) && !IsPlausible (plus))
                    return null;

                string text = BuildReport (data, ai6V0, ai6V1, plus);
                byte[] body = Utf8NoBom.GetBytes (text);
                byte[] preamble = Encoding.UTF8.GetPreamble();
                var result = new byte[preamble.Length + body.Length];
                Buffer.BlockCopy (preamble, 0, result, 0, preamble.Length);
                Buffer.BlockCopy (body, 0, result, preamble.Length, body.Length);
                return new MemoryStream (result, false);
            }
            finally
            {
                input.Position = oldPosition;
            }
        }

        static bool IsPlausible (CandidateResult candidate)
        {
            return null != candidate && candidate.InstructionCount >= 3 && candidate.PushStringCount > 0;
        }

        static string BuildReport (byte[] data, CandidateResult ai6V0,
                                   CandidateResult ai6V1, CandidateResult plus)
        {
            var output = new StringBuilder();
            output.AppendLine ("GARbro Silky MES 零訊息指令檢視 v1");
            output.AppendLine ("訊息數量：0");
            output.AppendLine ("模式：唯讀預覽；不會輸出 N=/T= 翻譯文字，也不會參與 MES 回填。");
            output.AppendLine ("注意：零訊息標頭沒有足夠資訊確認引擎版本，以下均為候選解析，不代表已確認的指令格式。");
            output.AppendLine ("位址以原始 MES 檔案的位元組偏移表示；未知指令會以 DB 顯示。");
            output.AppendLine();

            AppendCandidate (output, data, ai6V0);
            AppendCandidate (output, data, ai6V1);
            if (null != plus)
                AppendCandidate (output, data, plus);
            return output.ToString();
        }

        static void AppendCandidate (StringBuilder output, byte[] data, CandidateResult candidate)
        {
            if (null == candidate)
                return;
            output.AppendLine ("============================================================");
            output.AppendFormat ("候選解析：{0}；程式碼起點 0x{1:X8}\n", candidate.Title, candidate.CodeOffset);
            output.AppendFormat ("指令數：{0}；已識別指令：{1}；字串：{2}（PUSH_STR：{3}）\n",
                candidate.InstructionCount, candidate.KnownInstructionCount,
                candidate.StringCount, candidate.PushStringCount);
            if (!candidate.IsComplete)
                output.AppendFormat ("解析中止：{0}\n", candidate.Error ?? "超過預覽限制。");
            if (!IsPlausible (candidate))
            {
                output.AppendLine ("此起點未通過基本檢查，僅供比對，不應視為有效反組譯。");
                AppendHexPreview (output, data, candidate.CodeOffset);
            }
            else
                output.AppendLine (candidate.Listing ?? string.Empty);
            output.AppendLine();
        }

        static void AppendHexPreview (StringBuilder output, byte[] data, int offset)
        {
            int length = Math.Min (64, Math.Max (0, data.Length - offset));
            for (int i = 0; i < length; i += 16)
            {
                int count = Math.Min (16, length - i);
                output.AppendFormat ("{0:X8}  ", offset + i);
                for (int j = 0; j < count; ++j)
                    output.AppendFormat ("{0:X2} ", data[offset + i + j]);
                output.AppendLine();
            }
        }

        static CandidateResult Disassemble (byte[] data, int codeOffset, CandidateDialect dialect)
        {
            var result = new CandidateResult
            {
                CodeOffset = codeOffset,
                Title = dialect == CandidateDialect.Ai6WinV0 ? "AI6WIN v0（起點 0x04）"
                    : dialect == CandidateDialect.Ai6WinV1 ? "AI6WIN v1（起點 0x04）"
                    : "Silky PLUS（第二標頭值為 0；起點 0x08）",
            };
            var listing = new StringBuilder();
            int position = codeOffset;
            while (position < data.Length)
            {
                if (result.InstructionCount >= MaxInstructions)
                {
                    result.IsComplete = false;
                    result.Error = "達到每個候選解析的指令數上限。";
                    break;
                }

                int start = position;
                byte opcode = data[position++];
                OperandInfo operand;
                if (!TryReadOperand (data, start, opcode, dialect, ref position, out operand))
                {
                    result.IsComplete = false;
                    result.Error = string.Format ("位移 0x{0:X8} 的指令運算元不完整或字串未終止。", start);
                    break;
                }

                ++result.InstructionCount;
                string mnemonic = GetMnemonic (opcode, dialect);
                if (null != mnemonic)
                    ++result.KnownInstructionCount;
                if (operand != null && operand.Kind == 'S')
                {
                    ++result.StringCount;
                    if (opcode == 0x33)
                        ++result.PushStringCount;
                }

                if (listing.Length < 4 * 1024 * 1024)
                    AppendInstruction (listing, data, start, position, opcode, mnemonic, operand, dialect, codeOffset);
                else
                {
                    result.IsComplete = false;
                    result.Error = "預覽文字達到 4 MiB 上限，後續指令未列出。";
                    break;
                }
            }
            result.Listing = listing.ToString();
            return result;
        }

        static bool TryReadOperand (byte[] data, int instructionOffset, byte opcode,
                                    CandidateDialect dialect, ref int position, out OperandInfo operand)
        {
            operand = null;
            char kind = GetOperandKind (opcode, dialect);
            if (kind == '\0')
                return true;

            var value = new OperandInfo { Kind = kind };
            if (kind == 'S')
            {
                int start = position;
                while (position < data.Length && data[position] != 0)
                {
                    if (position - start >= MaxStringBytes)
                        return false;
                    ++position;
                }
                if (position >= data.Length)
                    return false;
                int length = position - start;
                value.StringBytes = new byte[length];
                if (length > 0)
                    Buffer.BlockCopy (data, start, value.StringBytes, 0, length);
                ++position; // NUL terminator.
            }
            else if (kind == 'B')
            {
                if (position >= data.Length)
                    return false;
                value.ByteValue = data[position++];
            }
            else if (kind == 'I' || kind == 'A')
            {
                if (position > data.Length - 4)
                    return false;
                value.UIntValue = ReadUInt32BE (data, position);
                position += 4;
            }
            value.End = position;
            operand = value;
            return true;
        }

        static char GetOperandKind (byte opcode, CandidateDialect dialect)
        {
            if (opcode == 0x0A || opcode == 0x0B || opcode == 0x33)
                return 'S';
            if (opcode == 0x14 || opcode == 0x15 || opcode == 0x16)
                return 'A';
            if (opcode == 0x19)
                return 'I';
            if (opcode == 0x32)
                return 'I';

            if (dialect == CandidateDialect.Plus)
            {
                if (opcode == 0x1A) return 'I';
                if (opcode == 0x1B) return 'A';
                if (opcode == 0x1C) return 'B';
            }
            else
            {
                if (opcode == 0x1A) return 'A';
                if (opcode == 0x1B) return 'B';
                if (dialect == CandidateDialect.Ai6WinV1 && (opcode == 0x10 || opcode == 0x36))
                    return 'B';
            }
            return '\0';
        }

        static string GetMnemonic (byte opcode, CandidateDialect dialect)
        {
            switch (opcode)
            {
            case 0x00: return "YIELD";
            case 0x01: return "RETURN";
            case 0x02: return "LGDLOB1_I8";
            case 0x03: return "LGDLOB2_I16";
            case 0x04: return "LGDLOB3_VAR";
            case 0x05: return "LGDLOB4_VAR";
            case 0x06: return "LDLOC_VAR";
            case 0x07: return "LGDLOB5_I8";
            case 0x08: return "LGDLOB5_I16";
            case 0x09: return "LGDLOB5_I32";
            case 0x0A: return "STR_PRIMARY";
            case 0x0B: return "STR_SUPPLEMENT";
            case 0x0C: return "STGLOB1_I8";
            case 0x0D: return "STGLOB2_I16";
            case 0x0E: return "STGLOB3_VAR";
            case 0x0F: return "STGLOB4_VAR";
            case 0x10: return "STLOC_VAR";
            case 0x11: return "STGLOB5_I8";
            case 0x12: return "STGLOB6_I16";
            case 0x13: return "STGLOB7_I32";
            case 0x14: return "JUMP_IF_ZERO";
            case 0x15: return "JUMP";
            case 0x16: return "LIBREG";
            case 0x17: return "LIBCALL";
            case 0x18: return "SYSCALL";
            case 0x19: return "MESSAGE";
            case 0x1A: return dialect == CandidateDialect.Plus ? "CHOICE_VALUE" : "CHOICE";
            case 0x1B: return dialect == CandidateDialect.Plus ? "ADDRESS_1B" : "ESCAPE";
            case 0x1C: return dialect == CandidateDialect.Plus ? "ESCAPE" : null;
            case 0x1D: return "RESERVED_1D";
            case 0x32: return "PUSH_INT32";
            case 0x33: return "PUSH_STR";
            case 0x34: return "ADD";
            case 0x35: return "SUB";
            case 0x36: return "MUL";
            case 0x37: return "DIV";
            case 0x38: return "MOD";
            case 0x39: return "RAND";
            case 0x3A: return "LOGICAL_AND";
            case 0x3B: return "LOGICAL_OR";
            case 0x3C: return "BINARY_AND";
            case 0x3D: return "BINARY_OR";
            case 0x3E: return "LT";
            case 0x3F: return "GT";
            case 0x40: return "LE";
            case 0x41: return "GE";
            case 0x42: return "EQ";
            case 0x43: return "NEQ";
            case 0xFA: return "NOP_FA";
            case 0xFB: return "NOP_FB";
            case 0xFC: return "NOP_FC";
            case 0xFD: return "NOP_FD";
            case 0xFE: return "NOP_FE";
            case 0xFF: return "LINE";
            default: return null;
            }
        }

        static void AppendInstruction (StringBuilder output, byte[] data, int start, int end,
                                       byte opcode, string mnemonic, OperandInfo operand,
                                       CandidateDialect dialect, int codeOffset)
        {
            output.AppendFormat ("{0:X8}  ", start);
            int previewEnd = Math.Min (end, start + 20);
            for (int i = start; i < previewEnd; ++i)
                output.AppendFormat ("{0:X2} ", data[i]);
            if (end > previewEnd)
                output.Append ("... ");
            if (null == mnemonic)
                output.AppendFormat ("DB 0x{0:X2}", opcode);
            else
                output.Append (mnemonic);

            if (operand != null)
            {
                output.Append ("  ");
                if (operand.Kind == 'S')
                {
                    string value = DecodeString (operand.StringBytes, opcode, dialect);
                    output.Append ('"').Append (EscapeString (value)).Append ('"');
                    output.AppendFormat ("  [長度={0}]", operand.StringBytes.Length);
                }
                else if (operand.Kind == 'B')
                    output.AppendFormat ("0x{0:X2}", operand.ByteValue);
                else if (operand.Kind == 'I')
                    output.AppendFormat ("{0} (0x{1:X8})", unchecked ((int)operand.UIntValue), operand.UIntValue);
                else if (operand.Kind == 'A')
                {
                    long target = (long)codeOffset + operand.UIntValue;
                    output.AppendFormat ("相對值=0x{0:X8}，候選目標=0x{1:X8}", operand.UIntValue, target);
                }
            }
            output.AppendLine();
        }

        static string DecodeString (byte[] bytes, byte opcode, CandidateDialect dialect)
        {
            if (null == bytes || bytes.Length == 0)
                return string.Empty;
            if (dialect == CandidateDialect.Plus && opcode == 0x0A)
            {
                byte[] decoded;
                if (TryDecodePlusPrimary (bytes, out decoded))
                    return Cp932.GetString (decoded);
                return "[0x0A 原始資料] " + FormatHex (bytes, 32);
            }
            return Cp932.GetString (bytes);
        }

        static bool TryDecodePlusPrimary (byte[] input, out byte[] output)
        {
            var decoded = new List<byte> (input.Length * 2);
            int position = 0;
            while (position < input.Length)
            {
                byte value = input[position++];
                if ((value >= 0x81 && value <= 0xA0) || (value >= 0xE0 && value <= 0xF0))
                {
                    if (position >= input.Length)
                    {
                        output = null;
                        return false;
                    }
                    decoded.Add (value);
                    decoded.Add (input[position++]);
                }
                else
                {
                    int number = value - 0x7D62;
                    decoded.Add (unchecked ((byte)(number >> 8)));
                    decoded.Add (unchecked ((byte)number));
                }
            }
            output = decoded.ToArray();
            return true;
        }

        static string EscapeString (string value)
        {
            var output = new StringBuilder();
            int length = Math.Min (value.Length, 160);
            for (int i = 0; i < length; ++i)
            {
                char c = value[i];
                switch (c)
                {
                case '\\': output.Append ("\\\\"); break;
                case '"': output.Append ("\\\""); break;
                case '\r': output.Append ("\\r"); break;
                case '\n': output.Append ("\\n"); break;
                case '\t': output.Append ("\\t"); break;
                default:
                    if (char.IsControl (c))
                        output.AppendFormat ("\\u{0:X4}", (int)c);
                    else
                        output.Append (c);
                    break;
                }
            }
            if (value.Length > length)
                output.Append ("…");
            return output.ToString();
        }

        static string FormatHex (byte[] data, int maxLength)
        {
            int length = Math.Min (data.Length, maxLength);
            var output = new StringBuilder (length * 3);
            for (int i = 0; i < length; ++i)
            {
                if (i > 0)
                    output.Append (' ');
                output.Append (data[i].ToString ("X2"));
            }
            if (data.Length > length)
                output.Append (" …");
            return output.ToString();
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
    }

    /// <summary>
    /// Read-only text/structure preview for Silky AI6WIN data.arc members.
    /// MAP uses an ID/offset table followed by NUL-terminated UTF-16LE strings.
    /// HLG uses three interleaved UTF-8 strings per record (Japanese, English,
    /// Simplified Chinese). AREA is displayed only as raw 20-byte records; the
    /// meanings of those five DWORD fields have not yet been established.
    /// This helper does not participate in extraction, translation or packing.
    /// </summary>
    internal static class SilkyDataFilePreview
    {
        const int MaxPreviewBytes = 0x100000;
        const uint MaxRecords = 0x10000;
        static readonly Encoding Utf8 = new UTF8Encoding (false, true);
        static readonly Encoding Utf16LE = new UnicodeEncoding (false, false, true);

        internal static Stream TryCreate (IBinaryStream binary, string extension)
        {
            if (null == binary || string.IsNullOrEmpty (extension))
                return null;
            Stream input = binary.AsStream;
            if (null == input || !input.CanSeek || input.Length < 4 || input.Length > MaxPreviewBytes)
                return null;

            long oldPosition = input.Position;
            try
            {
                input.Position = 0;
                byte[] data;
                using (var copy = new MemoryStream())
                {
                    input.CopyTo (copy);
                    data = copy.ToArray();
                }

                string text;
                if (extension == ".map")
                    text = BuildMapPreview (data);
                else if (extension == ".hlg")
                    text = BuildHlgPreview (data);
                else if (extension == ".area")
                    text = BuildAreaPreview (data);
                else
                    return null;

                if (null == text)
                    return null;
                byte[] bytes = Utf8.GetBytes (text);
                return new MemoryStream (bytes, false);
            }
            catch (DecoderFallbackException)
            {
                return null;
            }
            catch (InvalidDataException)
            {
                return null;
            }
            finally
            {
                input.Position = oldPosition;
            }
        }

        static string BuildMapPreview (byte[] data)
        {
            if (data.Length < 4)
                return null;
            uint count = ReadUInt32LE (data, 0);
            long tableEnd = 4L + (long)count * 8;
            if (count == 0 || count > MaxRecords || tableEnd > data.Length)
                return null;

            var entries = new List<MapEntry> ((int)count);
            for (uint i = 0; i < count; ++i)
            {
                int recordOffset = checked (4 + (int)i * 8);
                uint id = ReadUInt32LE (data, recordOffset);
                uint stringOffset = ReadUInt32LE (data, recordOffset + 4);
                if (stringOffset < tableEnd || stringOffset > data.Length - 2 || 0 != (stringOffset & 1))
                    return null;

                int end = (int)stringOffset;
                while (end <= data.Length - 2 && (data[end] != 0 || data[end + 1] != 0))
                    end += 2;
                if (end > data.Length - 2)
                    return null;

                int length = end - (int)stringOffset;
                if (0 != (length & 1))
                    return null;
                string value = Utf16LE.GetString (data, (int)stringOffset, length);
                entries.Add (new MapEntry { Id = id, Offset = stringOffset, Value = value });
            }

            var output = new StringBuilder();
            output.AppendLine ("GARbro Silky MAP 字串表唯讀預覽 v1");
            output.AppendFormat ("項目數：{0}\n", count);
            output.AppendLine ("編碼：UTF-16LE；索引順序與原始 ID 保留。");
            output.AppendLine ("注意：此預覽不提供 MAP 回填／重建功能。");
            output.AppendLine();
            foreach (MapEntry entry in entries)
            {
                output.AppendFormat ("[{0}] ID={1} OFFSET=0x{2:X8}\n",
                    entry.Id.ToString ("D6", CultureInfo.InvariantCulture),
                    entry.Id.ToString (CultureInfo.InvariantCulture), entry.Offset);
                output.Append ("T=").AppendLine (EscapeValue (entry.Value));
            }
            return output.ToString();
        }

        sealed class MapEntry
        {
            public uint Id;
            public uint Offset;
            public string Value;
        }

        static string BuildHlgPreview (byte[] data)
        {
            if (data.Length < 4)
                return null;
            uint count = ReadUInt32LE (data, 0);
            long tableEnd = 4L + (long)count * 12;
            if (count == 0 || count > MaxRecords || tableEnd > data.Length)
                return null;

            var entries = new HlgEntry[(int)count];
            for (uint i = 0; i < count; ++i)
            {
                var entry = new HlgEntry();
                string[] values = new string[3];
                for (int language = 0; language < 3; ++language)
                {
                    int offsetField = checked (4 + ((int)i * 3 + language) * 4);
                    uint stringOffset = ReadUInt32LE (data, offsetField);
                    if (stringOffset < tableEnd || stringOffset >= data.Length)
                        return null;

                    int end = (int)stringOffset;
                    while (end < data.Length && data[end] != 0)
                        ++end;
                    if (end >= data.Length)
                        return null;
                    values[language] = Utf8.GetString (data, (int)stringOffset, end - (int)stringOffset);
                }
                entry.Japanese = values[0];
                entry.English = values[1];
                entry.Chinese = values[2];
                entries[(int)i] = entry;
            }

            var output = new StringBuilder();
            output.AppendLine ("GARbro Silky HLG 多語言字串唯讀預覽 v1");
            output.AppendFormat ("項目數：{0}\n", count);
            output.AppendLine ("字串順序：日文／英文／簡體中文；編碼：UTF-8。");
            output.AppendLine ("注意：此預覽不提供 HLG 回填／重建功能。");
            output.AppendLine();
            for (int i = 0; i < entries.Length; ++i)
            {
                output.AppendFormat ("[{0:D6}]\n", i);
                output.Append ("JA=").AppendLine (EscapeValue (entries[i].Japanese));
                output.Append ("EN=").AppendLine (EscapeValue (entries[i].English));
                output.Append ("ZH=").AppendLine (EscapeValue (entries[i].Chinese));
            }
            return output.ToString();
        }

        sealed class HlgEntry
        {
            public string Japanese;
            public string English;
            public string Chinese;
        }

        static string BuildAreaPreview (byte[] data)
        {
            if (data.Length < 4)
                return null;
            uint count = ReadUInt32LE (data, 0);
            long expectedLength = 4L + (long)count * 20;
            if (count > MaxRecords || expectedLength != data.Length)
                return null;

            var output = new StringBuilder();
            output.AppendLine ("GARbro Silky AREA 原始記錄唯讀預覽 v1");
            output.AppendFormat ("記錄數：{0}\n", count);
            output.AppendLine ("每筆 20 bytes，拆為 5 個 little-endian DWORD。");
            output.AppendLine ("欄位語意尚未確認，以下只顯示原始值，不推定座標或資源索引。");
            output.AppendLine();
            for (uint i = 0; i < count; ++i)
            {
                int recordOffset = checked (4 + (int)i * 20);
                output.AppendFormat ("[{0:D6}] OFFSET=0x{1:X8}", i, recordOffset);
                for (int field = 0; field < 5; ++field)
                {
                    uint value = ReadUInt32LE (data, recordOffset + field * 4);
                    output.AppendFormat ("  DWORD{0}=0x{1:X8}", field, value);
                }
                output.AppendLine();
            }
            return output.ToString();
        }

        static string EscapeValue (string value)
        {
            var output = new StringBuilder (value.Length);
            foreach (char c in value)
            {
                switch (c)
                {
                case '\\': output.Append ("\\\\"); break;
                case '\r': output.Append ("\\r"); break;
                case '\n': output.Append ("\\n"); break;
                case '\t': output.Append ("\\t"); break;
                default:
                    if (char.IsControl (c))
                        output.AppendFormat (CultureInfo.InvariantCulture, "\\u{0:X4}", (int)c);
                    else
                        output.Append (c);
                    break;
                }
            }
            return output.ToString();
        }

        static uint ReadUInt32LE (byte[] data, int offset)
        {
            if (null == data || offset < 0 || offset > data.Length - 4)
                throw new InvalidDataException ("Silky data resource has an incomplete 32-bit field.");
            return (uint)data[offset] | ((uint)data[offset + 1] << 8) |
                   ((uint)data[offset + 2] << 16) | ((uint)data[offset + 3] << 24);
        }
    }
}
