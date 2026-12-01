// Copyright (c) 2026 SushiFlux
// Licensed under the AGPL-3.0-only.

using System.IO.Compression;
using System.Text;

namespace Cv.Server.Documents;

/// <summary>What <see cref="PdfBudget"/> found out about a PDF file.</summary>
public enum PdfBudgetVerdict
{
    Ok,
    /// <summary>Unpacking the file would produce more data than <see cref="PdfBudget.MaxUnpackedBytes"/> (a decompression bomb).</summary>
    TooMuchData,
    /// <summary>One image declares more pixels than <see cref="PdfBudget.MaxImagePixels"/>.</summary>
    ImageTooLarge,
    /// <summary>
    /// The file is encrypted, so its packed data could only be estimated from above, and that estimate exceeds
    /// <see cref="PdfBudget.MaxUnpackedBytes"/> or cannot be made (several expanding filters in a row).
    /// </summary>
    Encrypted,
    /// <summary>The file is built in a way the check cannot follow (a filter that cannot be found, say).</summary>
    Unreadable,
}

/// <param name="UnpackedBytes">Bytes the decoders would produce for the whole file, counted until the budget ran out.</param>
/// <param name="LargestImagePixels">Pixels of the largest image found (for the message when it is too large).</param>
public sealed record PdfBudgetResult(PdfBudgetVerdict Verdict, long UnpackedBytes, long LargestImagePixels);

/// <summary>
/// Measures how much memory a PDF would need when the renderer unpacks it, without unpacking it into memory. A PDF stores most of its
/// content packed (FlateDecode is zlib); a few megabytes of zeros pack into a few kilobytes, so a 1 MB upload can unpack to a gigabyte and a
/// 20 MB one to 20 GB. The Typst renderer runs inside the server process and would take the whole server down with it, so every PDF
/// attachment passes this check before Typst (or PdfPig) ever opens it: on upload, and again before every render that embeds it (an
/// attachment can come from an earlier version or from a restored backup).
/// <para>
/// What the renderer really unpacks decides what is counted. Typst embeds a PDF page through krilla and hayro-write (hayro-write 0.7.0,
/// src/lib.rs, write_page): it unpacks the whole content stream of every page and packs it again, while images, fonts and forms are copied
/// still packed (src/primitive.rs, WriteIndirect for Stream: raw_data). Reading the file unpacks object and cross-reference streams too.
/// So all of those share the memory budget <see cref="MaxUnpackedBytes"/>. An image only has to unpack to no more than the size it
/// declares, and its declared size is bounded by <see cref="MaxImagePixels"/>; screenshots stored as Flate-packed pixels easily add up
/// to hundreds of megabytes in an ordinary document and must not count as a bomb. A stream is only treated as an image when no page names
/// it as its contents, so a content stream that calls itself an image is still counted as content.
/// </para>
/// <para>
/// How: every indirect object ("12 0 obj") is parsed; for a stream, its filter chain is run through streaming decoders whose output is only
/// counted, never kept. The check stops as soon as a budget is used up. Content streams are also scanned for inline images (BI ... ID),
/// which carry their own size.
/// </para>
/// <para>
/// Every judgement leans to the safe side: the data of a stream is read up to the farther of its declared length and the next "endstream"
/// (a reader that trusts either one never gets more), intermediate results of a filter chain count as well (a decoder holds them in
/// memory), a page whose contents cannot be traced removes the image exemption for the whole file, and a filter that cannot be read is
/// refused instead of waved through.
/// </para>
/// <para>
/// Encrypted files (often only "protected against editing", opened with an empty password) are estimated instead of measured: their
/// stream data cannot be unpacked without decrypting it, but their dictionaries stay readable. Each stream counts with the most its
/// filters could make of its packed length (<see cref="MaxFlateRatio"/> and the like), images are held to their declared pixels only,
/// and object streams cannot be read, so their page contents stay unknown and no stream is exempted as an image. Cross-reference
/// streams are never encrypted and are unpacked for real. A file whose estimate exceeds the budget, or with a stream packed by more than
/// one expanding filter (its bound would run into the millions), is refused as <see cref="PdfBudgetVerdict.Encrypted"/>. A file that needs a password to open never gets this far
/// in use: PdfPig and the renderer cannot open it, and it is refused as unreadable.
/// </para>
/// </summary>
public static class PdfBudget
{
    /// <summary>
    /// Unpacked bytes allowed for everything the renderer holds in memory: page contents, object and cross-reference streams, fonts and
    /// all streams that are not images. A text PDF of 100 pages comes to a few megabytes (an eleven-megabyte manual full of screenshots:
    /// 8 MB without its images). 256 MB stays an order of magnitude above every real attachment. The renderer holds the content once
    /// unpacked and once packed again, so one render costs at most about half a gigabyte, and <see cref="RenderGate"/> runs at most four.
    /// </summary>
    public const long MaxUnpackedBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Pixels allowed for one image inside a PDF. An A4 page scanned at 600 dpi has 35 megapixels, an A3 page at 600 dpi 70; 100 megapixels
    /// leave room above both. The renderer copies images packed, but whoever opens the dossier decodes them, at up to 4 bytes per pixel.
    /// </summary>
    public const long MaxImagePixels = 100_000_000;

    /// <summary>
    /// Image data unpacked to verify that images are what they declare, across the whole file. This only bounds the time of the check:
    /// nothing of it is kept, and the renderer copies images packed. A 20 MB file of screenshots unpacks to about 750 MB (the manual: 410 MB
    /// from 11 MB); 2 GB leaves room above that and keeps the check within a few seconds.
    /// </summary>
    public const long MaxImageDataBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// A larger file is not read at all. Uploads are limited to 20 MB, so a larger PDF in the data folder never came through the upload;
    /// reading it whole for the check would itself be the memory problem.
    /// </summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

    /// <summary>
    /// Deflate's largest possible expansion: "the limit is 1032:1" (zlib, "zlib Technical Details", section "Maximum Compression Factor",
    /// https://zlib.net/zlib_tech.html): a length code of 258 bytes takes at least two bits, so one byte in gives at most 1032 bytes out.
    /// </summary>
    public const long MaxFlateRatio = 1032;

    /// <summary>
    /// LZW as in <see cref="LzwDecodeStream"/>: every code takes at least 9 bits and yields at most one table entry, and an entry is at
    /// most 3839 bytes long (each of the 3838 new codes 258..4095 extends an earlier entry by one byte). 3839 x 8 / 9 = 3412.4.
    /// </summary>
    public const long MaxLzwRatio = 3413;

    /// <summary>RunLength: a length byte of 129 and one data byte repeat that byte 128 times, so two bytes in give 128 out.</summary>
    public const long MaxRunLengthRatio = 64;

    /// <summary>Checks a PDF file on disk; see <see cref="Check(byte[])"/>.</summary>
    public static PdfBudgetResult CheckFile(string path)
    {
        var length = new FileInfo(path).Length;
        if (length > MaxFileBytes) return new PdfBudgetResult(PdfBudgetVerdict.TooMuchData, length, 0);
        return Check(File.ReadAllBytes(path));
    }

    /// <summary>Checks a PDF held in memory against <see cref="MaxUnpackedBytes"/> and <see cref="MaxImagePixels"/>.</summary>
    public static PdfBudgetResult Check(byte[] pdf) => Check(pdf, MaxUnpackedBytes, MaxImagePixels);

    internal static PdfBudgetResult Check(byte[] pdf, long maxUnpackedBytes, long maxImagePixels, long maxImageDataBytes = MaxImageDataBytes) =>
        new Scanner(pdf, maxUnpackedBytes, maxImagePixels, maxImageDataBytes).Run();

    /// <summary>Thrown inside the decoders the moment a budget is used up; ends the whole check.</summary>
    private sealed class BudgetExceededException : Exception;

    private sealed class Meter(long max)
    {
        public long Total { get; private set; }

        public void Add(long bytes)
        {
            Total += bytes;
            if (Total > max) throw new BudgetExceededException();
        }
    }

    /// <summary>How the unpacked data of a stream is accounted for.</summary>
    private enum StreamKind
    {
        /// <summary>Held in memory by the renderer: page contents, object and cross-reference streams, anything unclassified.</summary>
        Memory,
        /// <summary>An image the renderer copies packed; its unpacked data only has to fit the size it declares.</summary>
        Image,
    }

    private sealed record StreamObject(int Number, Dictionary<string, object?> Dict, int DataStart);

    private sealed class Scanner(byte[] data, long maxUnpackedBytes, long maxImagePixels, long maxImageDataBytes)
    {
        // Bytes of stream data handed to decoders, across all streams. In a well-formed file the streams do not overlap, so this stays below
        // the file size; only lying lengths make stream regions overlap. The bound keeps such a file from costing quadratic time.
        private long MaxInputBytes => 4L * data.Length + 1024 * 1024;

        // Unpacked object streams kept to look for page contents inside them; real files have a few hundred kilobytes
        private const int MaxObjectStreamBytes = 16 * 1024 * 1024;

        private long _inputBytes;
        private readonly Meter _memory = new(maxUnpackedBytes);
        private readonly Meter _imageData = new(maxImageDataBytes);
        private readonly Dictionary<int, int> _objects = [];
        private readonly Dictionary<int, object?> _resolved = [];
        private readonly HashSet<int> _contents = [];
        private bool _contentsComplete = true;
        private bool _encrypted;
        private bool _estimated;
        private long _largestImage;

        public PdfBudgetResult Run()
        {
            try
            {
                var headers = FindObjectHeaders();
                var streams = new List<StreamObject>();
                foreach (var (number, position) in headers)
                {
                    var lexer = new Lexer(data, position);
                    if (lexer.ReadValue(0) is not Dictionary<string, object?> dict) continue;
                    MarkContents(Get(dict, "Contents"));
                    if (lexer.TryReadStreamKeyword(out var dataStart)) streams.Add(new StreamObject(number, dict, dataStart));
                }

                // A cross-reference stream carries the trailer entries, the encryption dictionary among them
                _encrypted = TrailerHasEncrypt() || streams.Any(s => s.Dict.ContainsKey("Encrypt"));

                // First the streams a reader unpacks to find objects at all; page dictionaries inside them name more page contents
                var structure = streams.Where(s => Resolve(Get(s.Dict, "Type")) is PdfName { Value: "ObjStm" or "XRef" }).ToList();
                // Encrypted object streams cannot be read, so the page dictionaries in them stay unknown
                if (_encrypted && structure.Any(s => Resolve(Get(s.Dict, "Type")) is PdfName { Value: "ObjStm" })) _contentsComplete = false;
                foreach (var stream in structure)
                {
                    var verdict = CheckStream(stream, StreamKind.Memory);
                    if (verdict != PdfBudgetVerdict.Ok) return Result(verdict);
                }
                CompleteContents(streams);

                foreach (var stream in streams.Except(structure))
                {
                    // An image is only taken for one when no page names it as its contents: a page content stream that calls itself an image
                    // is still unpacked by the renderer
                    var kind = _contentsComplete && !_contents.Contains(stream.Number) && IsImage(stream.Dict) ? StreamKind.Image : StreamKind.Memory;
                    var verdict = CheckStream(stream, kind);
                    if (verdict != PdfBudgetVerdict.Ok) return Result(verdict);
                }
                return Result(PdfBudgetVerdict.Ok);
            }
            catch (BudgetExceededException)
            {
                // Once estimates of encrypted data are in the count, the budget was not used up by data that was really unpacked
                return Result(_estimated ? PdfBudgetVerdict.Encrypted : PdfBudgetVerdict.TooMuchData);
            }
        }

        private PdfBudgetResult Result(PdfBudgetVerdict verdict) => new(verdict, _memory.Total, _largestImage);

        // ---------- structure ----------

        /// <summary>
        /// Every "N G obj" in the file, in file order; the index keeps the last position of each number (a later revision of an object
        /// replaces the earlier one). The cross-reference table is not trusted: a reader that repairs a file searches for these headers too.
        /// </summary>
        private List<(int Number, int Position)> FindObjectHeaders()
        {
            var headers = new List<(int, int)>();
            var span = data.AsSpan();
            var from = 0;
            while (from < span.Length)
            {
                var hit = span[from..].IndexOf("obj"u8);
                if (hit < 0) break;
                var at = from + hit;
                from = at + 3;
                if (at + 3 < span.Length && Lexer.IsRegular(span[at + 3])) continue;
                // Backwards: whitespace, generation number, whitespace, object number
                var i = at - 1;
                if (i < 0 || !Lexer.IsWhite(span[i])) continue;
                while (i >= 0 && Lexer.IsWhite(span[i])) i--;
                var genEnd = i;
                while (i >= 0 && IsDigit(span[i])) i--;
                if (i == genEnd || i < 0 || !Lexer.IsWhite(span[i])) continue;
                while (i >= 0 && Lexer.IsWhite(span[i])) i--;
                var numEnd = i;
                while (i >= 0 && IsDigit(span[i])) i--;
                if (i == numEnd || (i >= 0 && Lexer.IsRegular(span[i]))) continue;
                if (numEnd - i > 9) continue;
                var number = int.Parse(Encoding.ASCII.GetString(span[(i + 1)..(numEnd + 1)]), System.Globalization.CultureInfo.InvariantCulture);
                _objects[number] = at + 3;
                headers.Add((number, at + 3));
            }
            return headers;
        }

        /// <summary>A classic trailer that points at an encryption dictionary. (Cross-reference streams are checked with the other streams.)</summary>
        private bool TrailerHasEncrypt()
        {
            var span = data.AsSpan();
            var from = 0;
            while (from < span.Length)
            {
                var hit = span[from..].IndexOf("trailer"u8);
                if (hit < 0) return false;
                var position = from + hit + 7;
                from = position;
                if (new Lexer(data, position).ReadValue(0) is Dictionary<string, object?> trailer && trailer.ContainsKey("Encrypt")) return true;
            }
            return false;
        }

        /// <summary>Notes the object numbers a /Contents entry points at: one stream or an array of them.</summary>
        private void MarkContents(object? value)
        {
            switch (value)
            {
                case PdfRef reference:
                    _contents.Add(reference.Number);
                    break;
                case List<object?> list:
                    foreach (var item in list) if (item is PdfRef part) _contents.Add(part.Number);
                    break;
            }
        }

        /// <summary>
        /// Every content reference must end at a stream this check has seen. An indirect array is followed once; anything else (an array
        /// inside an object stream, say) means the page contents are not fully known, and then no stream is exempted as an image.
        /// </summary>
        private void CompleteContents(List<StreamObject> streams)
        {
            var streamNumbers = streams.Select(s => s.Number).ToHashSet();
            foreach (var number in _contents.ToList())
            {
                if (streamNumbers.Contains(number)) continue;
                if (Resolve(new PdfRef(number, 0)) is List<object?> list && list.All(item => item is PdfRef part && streamNumbers.Contains(part.Number)))
                {
                    MarkContents(list);
                    continue;
                }
                _contentsComplete = false;
            }
        }

        private bool IsImage(Dictionary<string, object?> dict) =>
            Resolve(Get(dict, "Subtype")) is PdfName { Value: "Image" } && Integer(Get(dict, "Width")) > 0 && Integer(Get(dict, "Height")) > 0;

        private PdfBudgetVerdict CheckStream(StreamObject stream, StreamKind kind)
        {
            var dict = stream.Dict;

            // Whatever declares a size is held to it, image or not
            var width = Integer(Get(dict, "Width"));
            var height = Integer(Get(dict, "Height"));
            if (width > 0 && height > 0)
            {
                var pixels = width.Value > maxImagePixels || height.Value > maxImagePixels ? long.MaxValue : width.Value * height.Value;
                _largestImage = Math.Max(_largestImage, pixels);
                if (pixels > maxImagePixels) return PdfBudgetVerdict.ImageTooLarge;
            }

            if (!TryFilters(dict, out var filters, out var parms)) return PdfBudgetVerdict.Unreadable;
            // A Crypt filter decrypts (or passes through with Identity): it changes nothing in size, but the data behind it is encrypted.
            // Cross-reference streams are stored unencrypted (readers skip them when decrypting), so they are unpacked for real; a stream
            // that only claims to be one is then measured like any unencrypted stream, which is never less safe than an estimate.
            var isXRef = Resolve(Get(dict, "Type")) is PdfName { Value: "XRef" };
            var encryptedData = (_encrypted && !isXRef) || filters.Contains("Crypt");
            for (var i = filters.Count - 1; i >= 0; i--)
            {
                if (filters[i] != "Crypt") continue;
                filters.RemoveAt(i);
                parms.RemoveAt(i);
            }
            if (filters.Count == 0) return PdfBudgetVerdict.Ok;
            if (!Decodes(filters[0])) return PdfBudgetVerdict.Ok;

            var end = StreamEnd(dict, stream.DataStart);
            if (encryptedData)
            {
                // Images are copied packed by the renderer, so their pixel bound above is all that matters; everything else is estimated
                return kind == StreamKind.Image ? PdfBudgetVerdict.Ok : Estimate(filters, end - stream.DataStart);
            }

            _inputBytes += end - stream.DataStart;
            if (_inputBytes > MaxInputBytes) throw new BudgetExceededException();

            var source = new MemoryStream(data, stream.DataStart, end - stream.DataStart, writable: false);
            if (kind == StreamKind.Image)
            {
                // The most an image of this size can unpack to: 4 components (CMYK) at the declared bits per component, plus one predictor
                // byte per row. More than that is not image data.
                var bits = Math.Clamp(Integer(Get(dict, "BitsPerComponent")) ?? 8, 1, 16);
                var allowance = ((width!.Value * 4 * bits + 7) / 8 + 1) * height!.Value + 64 * 1024;
                return Decode(source, filters, parms, [new Meter(allowance), _imageData], scanInlineImages: false, capture: null);
            }
            var isObjectStream = Resolve(Get(dict, "Type")) is PdfName { Value: "ObjStm" };
            var capture = isObjectStream ? new MemoryStream() : null;
            var verdict = Decode(source, filters, parms, [_memory], scanInlineImages: !isObjectStream, capture);
            if (capture is not null) FindContentsIn(capture);
            return verdict;
        }

        /// <summary>
        /// The most an encrypted stream can unpack to, from its packed length and its filters, counted into the memory budget like
        /// unpacked data. Encryption covers strings and stream data only; dictionaries (filters, lengths, image sizes) stay readable.
        /// Each stage counts, as when unpacking for real. One expanding filter gives a bound a real file stays far below (a page of text
        /// packs maybe 5:1, the bound assumes 1032:1); two in a row multiply to millions and are refused, no real file needs them.
        /// </summary>
        private PdfBudgetVerdict Estimate(List<string> filters, long packedBytes)
        {
            _estimated = true;
            long size = packedBytes, total = 0;
            var expanding = 0;
            foreach (var filter in filters)
            {
                if (!Decodes(filter)) break;
                (long ratio, bool expands, bool halves) step = filter switch
                {
                    "FlateDecode" => (MaxFlateRatio, true, false),
                    "LZWDecode" => (MaxLzwRatio, true, false),
                    "RunLengthDecode" => (MaxRunLengthRatio, true, false),
                    // "z" stands for four zero bytes: 1:4 at most, small enough not to count as expanding
                    "ASCII85Decode" => (4, false, false),
                    _ => (1, false, true), // ASCIIHex: two digits per byte
                };
                if (step.expands && ++expanding > 1) return PdfBudgetVerdict.Encrypted;
                size = step.halves ? size / 2 + 1 : size * step.ratio;
                total += size;
            }
            _memory.Add(total);
            return PdfBudgetVerdict.Ok;
        }

        /// <summary>Page dictionaries stored in an object stream: their /Contents entries.</summary>
        private void FindContentsIn(MemoryStream capture)
        {
            var bytes = capture.ToArray();
            var from = 0;
            while (from < bytes.Length)
            {
                var hit = bytes.AsSpan(from).IndexOf("/Contents"u8);
                if (hit < 0) return;
                var at = from + hit + 9;
                from = at;
                if (at < bytes.Length && Lexer.IsRegular(bytes[at])) continue;
                MarkContents(new Lexer(bytes, at).ReadValue(0));
            }
        }

        /// <summary>
        /// Where the data of a stream ends. A declared length that is followed by "endstream" is what every reader uses; otherwise readers
        /// differ (some search for "endstream", some take the length anyway), so the farther of both is checked.
        /// </summary>
        private int StreamEnd(Dictionary<string, object?> dict, int dataStart)
        {
            var span = data.AsSpan();
            var found = span[dataStart..].IndexOf("endstream"u8);
            var searched = found < 0 ? span.Length : dataStart + found;
            var length = Integer(Get(dict, "Length"));
            if (length is null || length < 0 || length > span.Length - dataStart) return searched;
            var declared = dataStart + (int)length.Value;
            var after = declared;
            while (after < span.Length && Lexer.IsWhite(span[after])) after++;
            if (span[after..].StartsWith("endstream"u8)) return declared;
            return Math.Max(declared, searched);
        }

        private bool TryFilters(Dictionary<string, object?> dict, out List<string> filters, out List<Dictionary<string, object?>?> parms)
        {
            filters = [];
            parms = [];
            // (The short keys F and DP exist only in inline images; in a stream dictionary F names an external file.)
            var raw = Get(dict, "Filter");
            if (raw is null) return true;
            switch (Resolve(raw))
            {
                case null:
                    // A filter that is named but cannot be found: the data cannot be judged
                    return false;
                case PdfKeyword { Value: "null" }:
                    return true;
                case PdfName name:
                    filters.Add(FullFilterName(name.Value));
                    break;
                case List<object?> list:
                    foreach (var item in list)
                    {
                        if (Resolve(item) is not PdfName part) return false;
                        filters.Add(FullFilterName(part.Value));
                    }
                    break;
                default:
                    return false;
            }

            var decodeParms = Resolve(Get(dict, "DecodeParms"));
            for (var i = 0; i < filters.Count; i++)
            {
                var entry = decodeParms switch
                {
                    Dictionary<string, object?> single when i == 0 => single,
                    List<object?> list when i < list.Count => Resolve(list[i]) as Dictionary<string, object?>,
                    _ => null,
                };
                parms.Add(entry);
            }
            return true;
        }

        /// <summary>The full name of a filter; the short forms are the ones allowed in inline images, but readers accept them everywhere.</summary>
        internal static string FullFilterName(string name) => name switch
        {
            "Fl" => "FlateDecode",
            "LZW" => "LZWDecode",
            "RL" => "RunLengthDecode",
            "AHx" => "ASCIIHexDecode",
            "A85" => "ASCII85Decode",
            "DCT" => "DCTDecode",
            "CCF" => "CCITTFaxDecode",
            _ => name,
        };

        /// <summary>
        /// Filters whose output is counted. Flate, LZW and RunLength expand (zlib up to about 1:1000, LZW up to about 1:2700 per code,
        /// RunLength 1:64); the two ASCII filters only shrink, but they come first in chains like ASCII85 + Flate and must be undone to reach
        /// the packed data. Image filters (DCT, JPX, CCITT, JBIG2) end the chain: their output is pixels, bounded by the declared image size.
        /// An unknown filter ends it as well: no reader can decode it, so nothing behind it gets unpacked.
        /// </summary>
        private static bool Decodes(string filter) =>
            filter is "FlateDecode" or "LZWDecode" or "RunLengthDecode" or "ASCIIHexDecode" or "ASCII85Decode";

        private PdfBudgetVerdict Decode(Stream source, List<string> filters, List<Dictionary<string, object?>?> parms, Meter[] meters, bool scanInlineImages, MemoryStream? capture)
        {
            Stream current = source;
            for (var i = 0; i < filters.Count && Decodes(filters[i]); i++)
            {
                Stream decoded = filters[i] switch
                {
                    "FlateDecode" => Inflate(current),
                    "LZWDecode" => new LzwDecodeStream(current, EarlyChange(parms[i])),
                    "RunLengthDecode" => new RunLengthDecodeStream(current),
                    "ASCIIHexDecode" => new AsciiHexDecodeStream(current),
                    _ => new Ascii85DecodeStream(current),
                };
                // Every stage counts: a reader unpacks one filter after the other and holds each result in memory
                current = new CountingStream(decoded, meters);
            }

            var inline = scanInlineImages ? new InlineImageScanner(maxImagePixels) : null;
            var buffer = new byte[64 * 1024];
            try
            {
                int read;
                while ((read = current.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (capture is not null)
                    {
                        if (capture.Length + read <= MaxObjectStreamBytes) capture.Write(buffer, 0, read);
                        else _contentsComplete = false;
                    }
                    if (inline is null) continue;
                    inline.Feed(buffer.AsSpan(0, read));
                    _largestImage = Math.Max(_largestImage, inline.LargestPixels);
                    if (inline.TooLarge) return PdfBudgetVerdict.ImageTooLarge;
                }
            }
            catch (Exception ex) when (ex is not BudgetExceededException)
            {
                // Damaged data ends where a reader would stop as well; what was unpacked until then is counted
            }
            return PdfBudgetVerdict.Ok;
        }

        private static int EarlyChange(Dictionary<string, object?>? parms) =>
            parms is not null && parms.TryGetValue("EarlyChange", out var value) && value is long early ? (int)early : 1;

        /// <summary>zlib when the first two bytes are a valid zlib header (what the PDF format prescribes), raw deflate otherwise (what readers accept).</summary>
        private static Stream Inflate(Stream input)
        {
            var head = new byte[2];
            var count = input.ReadAtLeast(head, 2, throwOnEndOfStream: false);
            var prefixed = new PrefixedStream(head.AsMemory(0, count), input);
            var zlib = count == 2 && (head[0] & 0x0F) == 8 && (head[0] >> 4) <= 7 && ((head[0] << 8) | head[1]) % 31 == 0;
            return zlib ? new ZLibStream(prefixed, CompressionMode.Decompress) : new DeflateStream(prefixed, CompressionMode.Decompress);
        }

        // ---------- values ----------

        private static object? Get(Dictionary<string, object?> dict, string key) => dict.TryGetValue(key, out var value) ? value : null;

        private object? Resolve(object? value, int depth = 0)
        {
            if (value is not PdfRef reference) return value;
            if (depth > 8) return null;
            if (_resolved.TryGetValue(reference.Number, out var known)) return known;
            object? result = null;
            if (_objects.TryGetValue(reference.Number, out var position))
            {
                _resolved[reference.Number] = null; // a reference cycle ends here
                result = Resolve(new Lexer(data, position).ReadValue(0), depth + 1);
            }
            _resolved[reference.Number] = result;
            return result;
        }

        private long? Integer(object? value) => Resolve(value) switch
        {
            long number => number,
            double real when real is >= long.MinValue and <= long.MaxValue => (long)real,
            _ => null,
        };

        private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';
    }

    // ---------- lexer ----------

    internal sealed record PdfName(string Value);

    internal sealed record PdfRef(int Number, int Generation);

    internal sealed record PdfKeyword(string Value);

    internal sealed class PdfString
    {
        public static readonly PdfString Instance = new();
    }

    /// <summary>
    /// Reads PDF objects: dictionaries, arrays, names (with #xx escapes undone, so "/Fl#61teDecode" is FlateDecode), numbers, references,
    /// strings (skipped) and comments. Nesting and sizes are bounded; whatever it does not understand is stepped over, never looped on.
    /// </summary>
    internal sealed class Lexer(byte[] data, int position)
    {
        private const int MaxDepth = 32;
        private const int MaxItems = 100_000;
        private int _pos = position;

        public static bool IsWhite(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

        public static bool IsDelimiter(byte b) => b is (byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%';

        public static bool IsRegular(byte b) => !IsWhite(b) && !IsDelimiter(b);

        public void SkipWhiteAndComments()
        {
            while (_pos < data.Length)
            {
                if (IsWhite(data[_pos])) { _pos++; continue; }
                if (data[_pos] == '%')
                {
                    while (_pos < data.Length && data[_pos] != '\n' && data[_pos] != '\r') _pos++;
                    continue;
                }
                break;
            }
        }

        /// <summary>After a dictionary: the keyword "stream" and its line end; <paramref name="dataStart"/> is where the data begins.</summary>
        public bool TryReadStreamKeyword(out int dataStart)
        {
            dataStart = 0;
            SkipWhiteAndComments();
            if (!data.AsSpan(_pos).StartsWith("stream"u8)) return false;
            var p = _pos + 6;
            if (p < data.Length && IsRegular(data[p])) return false;
            // Some writers put blanks before the line end; the line end is CR LF or LF (a lone CR is accepted as well)
            while (p < data.Length && (data[p] == ' ' || data[p] == '\t')) p++;
            if (p < data.Length && data[p] == '\r') p++;
            if (p < data.Length && data[p] == '\n') p++;
            dataStart = p;
            return true;
        }

        public object? ReadValue(int depth)
        {
            SkipWhiteAndComments();
            if (_pos >= data.Length) return null;
            var b = data[_pos];
            if (depth > MaxDepth) { _pos++; return null; }
            switch (b)
            {
                case (byte)'<' when _pos + 1 < data.Length && data[_pos + 1] == '<':
                    return ReadDictionary(depth);
                case (byte)'<':
                    while (_pos < data.Length && data[_pos] != '>') _pos++;
                    _pos++;
                    return PdfString.Instance;
                case (byte)'[':
                    return ReadArray(depth);
                case (byte)'(':
                    SkipLiteralString();
                    return PdfString.Instance;
                case (byte)'/':
                    return new PdfName(ReadName());
                // The end of the enclosing dictionary or array (a key without a value): left for the caller, never swallowed
                case (byte)'>' when _pos + 1 < data.Length && data[_pos + 1] == '>':
                case (byte)']':
                    return null;
            }
            if (IsDelimiter(b)) { _pos++; return null; }

            var token = ReadToken();
            if (!IsNumber(token)) return new PdfKeyword(token);
            if (!token.Contains('.') && long.TryParse(token, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var integer))
            {
                // "12 0 R" is a reference: look ahead without giving up the position if it is not
                var save = _pos;
                SkipWhiteAndComments();
                var generation = ReadToken();
                SkipWhiteAndComments();
                if (generation.Length > 0 && generation.All(char.IsAsciiDigit) && _pos < data.Length && data[_pos] == 'R'
                    && (_pos + 1 >= data.Length || !IsRegular(data[_pos + 1])) && integer is >= 0 and <= int.MaxValue && generation.Length <= 9)
                {
                    _pos++;
                    return new PdfRef((int)integer, int.Parse(generation, System.Globalization.CultureInfo.InvariantCulture));
                }
                _pos = save;
                return integer;
            }
            return double.TryParse(token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var real) ? real : null;
        }

        private Dictionary<string, object?> ReadDictionary(int depth)
        {
            _pos += 2;
            var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var items = 0; items < MaxItems; items++)
            {
                SkipWhiteAndComments();
                if (_pos >= data.Length) break;
                if (data[_pos] == '>' && _pos + 1 < data.Length && data[_pos + 1] == '>') { _pos += 2; break; }
                if (data[_pos] != '/')
                {
                    // An unclosed dictionary ends where its object or its data begins, as in a reader that repairs it
                    var rest = data.AsSpan(_pos);
                    if (rest.StartsWith("stream"u8) || rest.StartsWith("endobj"u8)) break;
                    // Not a key: step over whatever it is
                    var before = _pos;
                    ReadValue(depth + 1);
                    if (_pos == before) _pos++;
                    continue;
                }
                var key = ReadName();
                dict[key] = ReadValue(depth + 1);
            }
            return dict;
        }

        private List<object?> ReadArray(int depth)
        {
            _pos++;
            var list = new List<object?>();
            for (var items = 0; items < MaxItems; items++)
            {
                SkipWhiteAndComments();
                if (_pos >= data.Length) break;
                if (data[_pos] == ']') { _pos++; break; }
                var before = _pos;
                list.Add(ReadValue(depth + 1));
                if (_pos == before) _pos++;
            }
            return list;
        }

        private string ReadName()
        {
            _pos++; // the slash
            var bytes = new List<byte>();
            while (_pos < data.Length && IsRegular(data[_pos]) && bytes.Count < 256)
            {
                var c = data[_pos];
                if (c == '#' && _pos + 2 < data.Length && IsHex(data[_pos + 1]) && IsHex(data[_pos + 2]))
                {
                    bytes.Add((byte)(HexValue(data[_pos + 1]) << 4 | HexValue(data[_pos + 2])));
                    _pos += 3;
                    continue;
                }
                bytes.Add(c);
                _pos++;
            }
            return Encoding.Latin1.GetString(bytes.ToArray());
        }

        private string ReadToken()
        {
            var start = _pos;
            while (_pos < data.Length && IsRegular(data[_pos]) && _pos - start < 64) _pos++;
            return Encoding.Latin1.GetString(data, start, _pos - start);
        }

        private void SkipLiteralString()
        {
            _pos++;
            var nesting = 1;
            while (_pos < data.Length && nesting > 0)
            {
                var c = data[_pos++];
                if (c == '\\') _pos++;
                else if (c == '(') nesting++;
                else if (c == ')') nesting--;
            }
        }

        private static bool IsNumber(string token) =>
            token.Length > 0 && token.All(c => char.IsAsciiDigit(c) || c is '+' or '-' or '.') && token.Any(char.IsAsciiDigit);
    }

    internal static bool IsHex(byte b) => b is >= (byte)'0' and <= (byte)'9' or >= (byte)'a' and <= (byte)'f' or >= (byte)'A' and <= (byte)'F';

    internal static int HexValue(byte b) => b <= '9' ? b - '0' : (b | 0x20) - 'a' + 10;

    // ---------- inline images ----------

    /// <summary>
    /// Watches unpacked content for inline images ("BI /W 4000 /H 3000 ... ID"), whose size is declared in the content itself. Works on any
    /// chunking of the data; tokens longer than a few characters are of no interest and are cut.
    /// </summary>
    internal sealed class InlineImageScanner(long maxPixels)
    {
        private const int MaxDictTokens = 1000;
        private readonly StringBuilder _token = new();
        private bool _inDict;
        private int _dictTokens;
        private char _expect; // 'W' or 'H' after the key, else '\0'
        private long _width = -1, _height = -1;

        public bool TooLarge { get; private set; }

        public long LargestPixels { get; private set; }

        public void Feed(ReadOnlySpan<byte> chunk)
        {
            foreach (var b in chunk)
            {
                if (Lexer.IsRegular(b))
                {
                    if (_token.Length < 16) _token.Append((char)b);
                    continue;
                }
                EndToken();
                if (b == '/') _token.Append('/');
            }
        }

        private void EndToken()
        {
            if (_token.Length == 0) return;
            var token = _token.ToString();
            _token.Clear();
            if (!_inDict)
            {
                if (token == "BI") { _inDict = true; _dictTokens = 0; _width = _height = -1; _expect = '\0'; }
                return;
            }
            if (token == "ID")
            {
                if (_width > 0 && _height > 0)
                {
                    var pixels = _width > maxPixels || _height > maxPixels ? long.MaxValue : _width * _height;
                    LargestPixels = Math.Max(LargestPixels, pixels);
                    if (pixels > maxPixels) TooLarge = true;
                }
                _inDict = false;
                return;
            }
            if (++_dictTokens > MaxDictTokens) { _inDict = false; return; }
            if (token is "/W" or "/Width") { _expect = 'W'; return; }
            if (token is "/H" or "/Height") { _expect = 'H'; return; }
            if (_expect != '\0' && long.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                if (_expect == 'W') _width = value; else _height = value;
            }
            _expect = '\0';
        }
    }

    // ---------- streams ----------

    /// <summary>Passes the data through and adds every byte read to the shared budget.</summary>
    private sealed class CountingStream(Stream inner, Meter[] meters) : ReadOnlyStream
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            foreach (var meter in meters) meter.Add(read);
            return read;
        }
    }

    /// <summary>Bytes already taken from a stream (to look at a header), followed by the rest of it.</summary>
    private sealed class PrefixedStream(ReadOnlyMemory<byte> prefix, Stream rest) : ReadOnlyStream
    {
        private ReadOnlyMemory<byte> _prefix = prefix;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_prefix.IsEmpty) return rest.Read(buffer, offset, count);
            var n = Math.Min(count, _prefix.Length);
            _prefix[..n].CopyTo(buffer.AsMemory(offset, n));
            _prefix = _prefix[n..];
            return n;
        }
    }

    /// <summary>A forward-only stream that only reads.</summary>
    internal abstract class ReadOnlyStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A decoder that produces its output in pieces: <see cref="Produce"/> fills <see cref="Output"/>, reading from the source byte by byte.</summary>
    internal abstract class DecodeStream(Stream source) : ReadOnlyStream
    {
        private readonly byte[] _in = new byte[8192];
        private int _inPos, _inLen;
        private int _outPos;
        protected readonly List<byte> Output = new(8192);
        protected bool Finished;

        /// <summary>Adds output to <see cref="Output"/>; sets <see cref="Finished"/> at the end of the data.</summary>
        protected abstract void Produce();

        /// <summary>The next source byte, or -1 at its end.</summary>
        protected int NextByte()
        {
            if (_inPos == _inLen)
            {
                _inLen = source.Read(_in, 0, _in.Length);
                _inPos = 0;
                if (_inLen <= 0) { _inLen = 0; return -1; }
            }
            return _in[_inPos++];
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            while (_outPos == Output.Count)
            {
                if (Finished) return 0;
                Output.Clear();
                _outPos = 0;
                Produce();
            }
            var n = Math.Min(count, Output.Count - _outPos);
            Output.CopyTo(_outPos, buffer, offset, n);
            _outPos += n;
            return n;
        }
    }

    internal sealed class RunLengthDecodeStream(Stream source) : DecodeStream(source)
    {
        protected override void Produce()
        {
            var length = NextByte();
            if (length is < 0 or 128) { Finished = true; return; }
            if (length < 128)
            {
                for (var i = 0; i <= length; i++)
                {
                    var b = NextByte();
                    if (b < 0) { Finished = true; return; }
                    Output.Add((byte)b);
                }
                return;
            }
            var repeated = NextByte();
            if (repeated < 0) { Finished = true; return; }
            for (var i = 0; i < 257 - length; i++) Output.Add((byte)repeated);
        }
    }

    internal sealed class AsciiHexDecodeStream(Stream source) : DecodeStream(source)
    {
        private int _high = -1;

        protected override void Produce()
        {
            while (Output.Count < 4096)
            {
                var b = NextByte();
                if (b < 0 || b == '>')
                {
                    // An odd last digit counts as if followed by 0
                    if (_high >= 0) Output.Add((byte)(_high << 4));
                    Finished = true;
                    return;
                }
                if (!IsHex((byte)b)) continue;
                if (_high < 0) { _high = HexValue((byte)b); continue; }
                Output.Add((byte)(_high << 4 | HexValue((byte)b)));
                _high = -1;
            }
        }
    }

    internal sealed class Ascii85DecodeStream(Stream source) : DecodeStream(source)
    {
        private readonly int[] _group = new int[5];

        protected override void Produce()
        {
            var count = 0;
            while (Output.Count < 4096 || count > 0)
            {
                var b = NextByte();
                if (b < 0 || b == '~')
                {
                    if (count > 1)
                    {
                        for (var i = count; i < 5; i++) _group[i] = 84;
                        Emit(count - 1);
                    }
                    Finished = true;
                    return;
                }
                if (Lexer.IsWhite((byte)b)) continue;
                if (b == 'z' && count == 0)
                {
                    Output.AddRange((ReadOnlySpan<byte>)[0, 0, 0, 0]);
                    continue;
                }
                if (b is < '!' or > 'u') continue;
                _group[count++] = b - '!';
                if (count == 5)
                {
                    Emit(4);
                    count = 0;
                }
            }
        }

        private void Emit(int bytes)
        {
            uint value = 0;
            foreach (var digit in _group) value = unchecked(value * 85 + (uint)digit);
            for (var i = 0; i < bytes; i++) Output.Add((byte)(value >> (24 - 8 * i)));
        }
    }

    /// <summary>The LZW variant of PDF: 9 to 12 bit codes, most significant bit first, 256 clears the table, 257 ends the data.</summary>
    internal sealed class LzwDecodeStream(Stream source, int earlyChange) : DecodeStream(source)
    {
        private const int Clear = 256, End = 257, MaxCodes = 4096;
        private readonly int[] _prefix = new int[MaxCodes];
        private readonly byte[] _suffix = new byte[MaxCodes];
        private readonly byte[] _first = new byte[MaxCodes];
        private readonly int[] _length = new int[MaxCodes];
        private readonly byte[] _scratch = new byte[MaxCodes];
        private int _next = 258, _codeBits = 9, _previous = -1;
        private int _bitBuffer, _bitCount;
        private bool _initialized;

        protected override void Produce()
        {
            if (!_initialized)
            {
                for (var i = 0; i < 256; i++) { _prefix[i] = -1; _suffix[i] = (byte)i; _first[i] = (byte)i; _length[i] = 1; }
                _initialized = true;
            }
            while (Output.Count < 4096)
            {
                var code = NextCode();
                if (code is < 0 or End) { Finished = true; return; }
                if (code == Clear) { _next = 258; _codeBits = 9; _previous = -1; continue; }
                if (_previous < 0)
                {
                    if (code > 255) { Finished = true; return; }
                    Output.Add((byte)code);
                    _previous = code;
                    continue;
                }
                int first;
                if (code < _next && code != Clear && code != End) { Append(code); first = _first[code]; }
                else if (code == _next) { first = _first[_previous]; Append(_previous); Output.Add((byte)first); }
                else { Finished = true; return; }

                if (_next < MaxCodes)
                {
                    _prefix[_next] = _previous;
                    _suffix[_next] = (byte)first;
                    _first[_next] = _first[_previous];
                    _length[_next] = _length[_previous] + 1;
                    _next++;
                    if (_next + earlyChange >= 1 << _codeBits && _codeBits < 12) _codeBits++;
                }
                _previous = code;
            }
        }

        private void Append(int code)
        {
            var length = _length[code];
            for (int i = length - 1, c = code; i >= 0; i--, c = _prefix[c]) _scratch[i] = _suffix[c];
            Output.AddRange((ReadOnlySpan<byte>)_scratch.AsSpan(0, length));
        }

        private int NextCode()
        {
            while (_bitCount < _codeBits)
            {
                var b = NextByte();
                if (b < 0) return -1;
                _bitBuffer = (_bitBuffer << 8 | b) & 0xFFFFFF;
                _bitCount += 8;
            }
            var code = (_bitBuffer >> (_bitCount - _codeBits)) & ((1 << _codeBits) - 1);
            _bitCount -= _codeBits;
            return code;
        }
    }
}
