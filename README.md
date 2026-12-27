GARbro
======

Visual Novels resource browser.

> [!IMPORTANT]
> **.NET 10 migration**
>
> We are planning to migrate to .NET 10, which will bring performance improvements and a better development experience.
>
> You should try [our new version](https://github.com/crskycode/GARbro/actions?query=branch%3Anet10-migration) first, and fall back to the [.NET Framework version](https://github.com/crskycode/GARbro/releases) if you run into any issues.
>
> If you're willing, you can report any problems you encounter in the [issues](https://github.com/crskycode/GARbro/issues).

Requires .NET Framework v4.7.2 or newer (https://dotnet.microsoft.com/en-us/download/dotnet-framework/net472)

[Supported formats](https://morkt.github.io/GARbro/supported.html)

[Download latest release](https://github.com/crskycode/GARbro/releases)

Operation
---------

Browse through the file system to a file of interest.  If you think it's an
archive, try to 'enter' inside by pressing 'Enter' on it.  If GARbro
recognizes format its contents will be displayed just like regular file
system.  Some archives are encrypted, so you will be asked for credentials or
a supposed game title.  If game is not listed among presented options then
most likely archive could not be opened by current GARbro version.

Files could be extracted from archives by pressing 'F4', with all images and
audio converted to common formats in the process, of course if game format
itself is recognized.

When displaying file system contents GARbro assigns types to files based on
their names extension (so it's not always correct).  If types are misapplied,
it could be changed by selecting files and assigning type manually via context
menu 'Assign file type'.

Silky AI6WIN HLG translation
----------------------------

The AI6WIN-SILKY ARC handler supports exporting and rebuilding the multilingual
string tables stored in `.HLG` members. This is separate from the read-only
`.MAP` and `.AREA` previews.

1. Open the Silky AI6WIN archive and extract the members with `F4`. For each
   valid `.HLG` member, GARbro writes both the original binary `.HLG` file and
   a UTF-8-with-BOM `.HLG.txt` translation sidecar next to it.
2. Edit the `.HLG.txt` sidecar in a UTF-8-capable text editor. Keep the header,
   `#COUNT` value, row count, row order, and row indexes unchanged. The three
   columns are Japanese (`JA`), English (`EN`), and Simplified Chinese (`ZH`).
   The header and each row are tab-separated; the file begins with these lines
   (the separators shown between fields are literal tab characters):

   ```text
   #GARbro-SILKY-HLG<TAB>1
   #COUNT<TAB>42
   #FIELDS<TAB>INDEX<TAB>JA<TAB>EN<TAB>ZH
   0<TAB>Japanese text<TAB>English text<TAB>Simplified Chinese text
   ```

   Replace each `<TAB>` marker in this example with one actual tab character;
   do not type the marker itself. Empty cells are allowed. The text format
   escapes backslash, tab, carriage return, and line feed as `\\`, `\t`, `\r`,
   and `\n` respectively. Do not insert a literal NUL character.
3. Keep each edited `.HLG.txt` beside its matching original `.HLG` template.
   Use `Ctrl+A` to select the extracted original members and their sidecars,
   then create an `ARC/AI6WIN-SILKY` archive with `F3`. GARbro consumes the matching `.HLG.txt` sidecar as translation
   data and does not add the sidecar itself as an archive member.
4. HLG string offsets are updated for edited text. The rebuilt table is parsed
   again and its record count and all three language strings are checked before
   the member is accepted. The ARC writer then applies the existing Silky LZSS
   compression path, falling back to uncompressed storage when compression
   would make the member larger.

Do not remove the original `.HLG` template before rebuilding. Missing templates,
changed row counts or indexes, malformed escapes, invalid UTF-8, and invalid
HLG offsets are rejected instead of silently producing a partially rebuilt
string table. Keep a backup of the original archive before testing translated
files in the game.

Silky AI6WIN HLG 翻譯／回填（繁體中文）
-----------------------------------------

1. 在 GARbro 開啟 `ARC/AI6WIN-SILKY` 封包並按 `F4` 解包。有效的 `.HLG`
   會同時輸出原始二進位檔及同目錄的 `.HLG.txt`。
2. 使用 UTF-8 編輯器修改 `.HLG.txt`。請保留檔頭、`#COUNT`、欄位名稱、
   列數及原始索引順序；三欄依序為日文 `JA`、英文 `EN`、簡體中文 `ZH`。
   可以保留空欄，但不可新增、刪除或重排資料列。
3. `\\`、`\t`、`\r`、`\n` 分別代表反斜線、定位字元、回車及換行；
   不可在字串中放入 NUL。修改後的 `.HLG.txt` 必須與對應原始 `.HLG`
   放在一起。在解包資料夾按 `Ctrl+A` 全選原始成員與 sidecar，再按 `F3`，
   並選擇 `ARC/AI6WIN-SILKY` 格式。
4. 回填會保留原始資料區及未知尾端資料，將修改後的 UTF-8 字串附加到檔尾，
   更新相應的字串位移，再重新解析並核對筆數及三語內容。sidecar 不會成為
   ARC 成員；封包 writer 仍使用原有 Silky LZSS 壓縮與較大時改存原始資料的
   fallback。

請勿刪除原始 `.HLG` 模板；缺少模板、欄位格式錯誤、索引順序或筆數改變、
無效 UTF-8、未終止字串及錯誤位移都會被拒絕。正式測試前請先備份原始封包。

Silky AI6WIN MAP translation
-----------------------------

The Silky AI6WIN ARC handler also exports `.MAP` string tables as UTF-8-with-BOM
`.MAP.txt` sidecars while preserving the original binary `.MAP` members. The
sidecar keeps the source row order, numeric ID and original offset as immutable
columns, and embeds a SHA-256 fingerprint of the exact original MAP bytes; only
the final `TEXT` column is editable. A sidecar copied from a different or changed
MAP template is rejected. Keep the binary template and its sidecar together when
rebuilding the ARC. The writer appends changed
UTF-16LE strings to the original MAP, updates only the affected offset fields,
and reparses the result to verify all IDs and strings. An unchanged sidecar
returns a byte-identical MAP member. The `.MAP.txt` sidecar is consumed by the
ARC writer and is not stored as a separate archive member.

Silky AI6WIN MAP 翻譯／回填（繁體中文）
--------------------------------------

解包 Silky AI6WIN 封包時，每個有效 `.MAP` 會同時保留原始二進位檔，並產生
UTF-8 BOM 的 `.MAP.txt`。文字檔中的 `INDEX`、`ID`、`OFFSET`、筆數、列順序
及來源 SHA-256 都是驗證欄位；只有最後的 `TEXT` 欄可以修改。請勿刪除、
重排或手動修改這些欄位，也不要將其他 MAP 的文字檔套用到不同原始檔。

回填時將原始 `.MAP` 與對應 `.MAP.txt` 一起選取建立 `ARC/AI6WIN-SILKY`。
程式會把變更字串以 UTF-16LE 附加到原始資料尾端，只更新該列的字串位移，
保留原 ID、原始資料與未知尾端，並在寫入 ARC 前重新解析及逐列核對。
未修改的 MAP 會維持二進位完全一致；`.MAP.txt` 會被當成翻譯資料消耗，
不會成為封包中的額外成員。

Known limitations in the inspected AI6WIN sample
------------------------------------------------

- The five `.MP3` members in the inspected `data.arc` sample do not begin with
  standard MPEG Layer III frame sync data. They are not currently recognized by
  GARbro's normal MP3 audio reader, so playback or audio preview is not supported
  for these members. They are extracted as raw binary data; renaming them or
  forcing the audio type will not make them valid MP3 streams. Their internal
  audio/container format still requires separate analysis.
- Silky MES translation sidecars already expose the speaker/name field as
  `N=+name`; `N=-` means the record has no name field. HLG tables contain only
  the three language columns described above and do not provide this MES `N=`
  field. The inspected `data.arc` contains 42 members (AREA, HLG, MAP, and MP3)
  but no MES members, so it cannot provide a verified list of MES speaker names.
  `SYSTEM_TW.MAP` currently has about 14 name-like candidates, but they have
  not yet been cross-checked against MES `N=` records or confirmed as character
  identities.

目前樣本限制（繁體中文）：

- 這份 `data.arc` 的五個 `.MP3` 成員沒有標準 MPEG Layer III frame sync，
  GARbro 目前不能將它們當一般 MP3 播放或預覽；現階段只保留原始二進位解包，
  尚未加入未經驗證的解碼器。
- MES 匯出文字中的 `N=+名稱` 是角色／說話者名稱欄位，`N=-` 表示該筆沒有名稱欄位。
  目前檢查的 `data.arc` 沒有 MES 成員，因此無法從它直接取得已確認的 `N=` 名單。
  `SYSTEM_TW.MAP` 約有 14 筆疑似人名線索，但尚未與 MES 名稱欄位交叉確認。

GUI Hotkeys
-----------

<table>
<tr><td><kbd>Enter</kbd></td><td>                   Try to open selected file as archive -OR- playback audio file</td></tr>
<tr><td><kbd>Ctrl</kbd>+<kbd>PgDn</kbd></td><td>    Try to open selected file as archive</td></tr>
<tr><td><kbd>Ctrl</kbd>+<kbd>E</kbd></td><td>       Open current folder in Windows Explorer</td></tr>
<tr><td><kbd>Backspace</kbd></td><td>               Go back</td></tr>
<tr><td><kbd>Alt</kbd>+<kbd>&rarr;</kbd></td><td>   Go forward</td></tr>
<tr><td><kbd>Ctrl</kbd>+<kbd>PgUp</kbd></td><td>    Go to parent directory</td></tr>
<tr><td><kbd>Ctrl</kbd>+<kbd>O</kbd></td><td>       Choose file to open as archive</td></tr>
<tr><td><kbd>Ctrl</kbd>+<kbd>A</kbd></td><td>       Select all files</td></tr>
<tr><td><kbd>Space</kbd></td><td>                   Select next file</td></tr>
<tr><td><kbd>Numpad +</kbd></td><td>                Select files matching specified mask</td></tr>
<tr><td><kbd>F3</kbd></td><td>                      Create archive</td></tr>
<tr><td><kbd>F4</kbd></td><td>                      Extract selected files</td></tr>
<tr><td><kbd>F5</kbd></td><td>                      Refresh view</td></tr>
<tr><td><kbd>F6</kbd></td><td>                      Convert selected files</td></tr>
<tr><td><kbd>Delete</kbd></td><td>                  Delete selected files</td></tr>
<tr><td><kbd>Ctrl</kbd>+<kbd>H</kbd></td><td>       Fit window to a displayed image</td></tr>
<tr><td><kbd>Alt</kbd>+<kbd>Shift</kbd>+<kbd>M</kbd></td><td>   Hide menu bar</td></tr>
<tr><td><kbd>Alt</kbd>+<kbd>Shift</kbd>+<kbd>T</kbd></td><td>   Hide tool bar</td></tr>
<tr><td><kbd>Alt</kbd>+<kbd>Shift</kbd>+<kbd>S</kbd></td><td>   Hide status bar</td></tr>
<tr><td><kbd>Ctrl</kbd>+<kbd>S</kbd></td><td>       Toggle scaling of large images</td></tr>
<tr><td><kbd>Ctrl</kbd>+<kbd>Q</kbd></td><td>       Exit</td></tr>
</table>

Author
------

Written by [morkt](https://github.com/morkt/GARbro) under [MIT License](https://github.com/morkt/GARbro/blob/master/LICENSE).

Korean translation by [mireado](https://github.com/mireado), [overworks](https://github.com/overworks)

Simplified Chinese translation by [elasticblitz](https://github.com/elasticblitz), [PeratX](https://github.com/PeratX) and [taroxd](https://github.com/taroxd)

Japanese translation by [haniwa55](https://github.com/haniwa55)

Contributors
------

<a href="https://github.com/crskycode/GARbro/graphs/contributors">
  <img src="https://contrib.rocks/image?repo=crskycode/GARbro" />
</a>
