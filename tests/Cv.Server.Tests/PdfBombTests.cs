// Copyright (c) 2026 SushiFlux
// Licensed under the AGPL-3.0-only.

using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Cv.Server.Documents;
using Cv.Server.Tests.Support;

namespace Cv.Server.Tests;

/// <summary>
/// PDF decompression bombs: a small PDF whose packed content unpacks to hundreds of megabytes (or declares a gigantic image) is refused
/// before the renderer sees it - on upload, and on every render of a stored attachment that never went through the upload check.
/// </summary>
public sealed class PdfBombTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // 300 MB of zeros packed: about 300 KB, above the 256 MB budget once unpacked. Built once, streaming, never held unpacked.
    private static readonly Lazy<byte[]> Bomb = new(() => ZlibOfZeros(300L * 1024 * 1024));

    // The same packed again: one unpacking gives only the 300 KB above, the second the 300 MB
    private static readonly Lazy<byte[]> DoubleBomb = new(() => Zlib(Bomb.Value));

    // ---------- upload ----------

    [Fact]
    public async Task A_flate_bomb_is_refused_on_upload_and_nothing_is_stored()
    {
        var (user, userId) = await NewUser("bomb-upload");

        var response = await Upload(user, PdfWithContent(Bomb.Value, "/FlateDecode"), "zeugnis.pdf");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("file.pdf_too_much_data", await response.CodeAsync());
        Assert.Equal(256, (await response.JsonAsync()).GetProperty("params").GetProperty("maxMegabytes").GetInt32());
        Assert.Empty((await (await user.GetAsync("/api/attachments")).JsonAsync()).EnumerateArray());
        var folder = Path.Combine(server.DataDir, "attachments", Guid.Parse(userId).ToString("N"));
        Assert.True(!Directory.Exists(folder) || Directory.GetFiles(folder).Length == 0);
    }

    [Fact]
    public async Task A_bomb_packed_twice_is_unpacked_twice_and_refused()
    {
        var (user, _) = await NewUser("bomb-double");

        var response = await Upload(user, PdfWithContent(DoubleBomb.Value, "[/FlateDecode /Fl]"), "zeugnis.pdf");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("file.pdf_too_much_data", await response.CodeAsync());
    }

    [Fact]
    public async Task A_pdf_image_with_a_gigantic_declared_size_is_refused_with_the_numbers()
    {
        var (user, _) = await NewUser("bomb-image");

        var response = await Upload(user, PdfWithImage(60_000, 60_000), "scan.pdf");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("file.pdf_image_too_large", await response.CodeAsync());
        var parameters = (await response.JsonAsync()).GetProperty("params");
        Assert.Equal(3600, parameters.GetProperty("megapixels").GetInt64());
        Assert.Equal(100, parameters.GetProperty("maxMegapixels").GetInt64());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_permission_protected_certificate_is_accepted_and_rendered_into_the_dossier(bool aes)
    {
        var (user, _) = await NewUser(aes ? "enc-certificate-aes" : "enc-certificate-rc4");
        var baseline = await (await user.PostAsync("/api/applications", new { jobTitle = "Lead", company = "Firma" })).JsonAsync();
        var baselinePages = PdfText.PageCount(await (await user.GetAsync($"/api/applications/{baseline.GetProperty("id").GetString()}/dossier/preview")).Content.ReadAsByteArrayAsync(Ct));

        var uploaded = await Upload(user, ProtectedCertificate(aes: aes), "zeugnis-geschuetzt.pdf", title: "Geschütztes Zeugnis");

        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        var attachmentId = (await uploaded.JsonAsync()).GetProperty("id").GetString();
        var app = await (await user.PostAsync("/api/applications", new { jobTitle = "Lead", company = "Firma", attachmentIds = new[] { attachmentId } })).JsonAsync();
        var preview = await user.GetAsync($"/api/applications/{app.GetProperty("id").GetString()}/dossier/preview");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var pdf = await preview.Content.ReadAsByteArrayAsync(Ct);
        // Both pages of the certificate are in the dossier, and their text was decrypted (not copied as unreadable bytes)
        Assert.Equal(baselinePages + 2, PdfText.PageCount(pdf));
        var text = PdfText.All(pdf);
        Assert.Contains("Zeugnis Seite 1", text);
        Assert.Contains("Zeugnis Seite 2", text);
    }

    [Fact]
    public async Task An_encrypted_bomb_and_an_encrypted_double_flate_stream_are_refused()
    {
        var (user, _) = await NewUser("enc-bomb");

        var bomb = await Upload(user, EncryptedPdf([.. CertificateFrame(contents: "5 0 R"), new PdfObject(5, "/Filter /FlateDecode", Bomb.Value)]), "bombe.pdf");
        var twice = await Upload(user, EncryptedPdf([.. CertificateFrame(contents: "5 0 R"), new PdfObject(5, "/Filter [/FlateDecode /FlateDecode]", Zlib(Zlib("BT ET"u8.ToArray())))]), "doppelt.pdf");

        foreach (var response in new[] { bomb, twice })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("file.pdf_encrypted", await response.CodeAsync());
            Assert.Equal(256, (await response.JsonAsync()).GetProperty("params").GetProperty("maxMegabytes").GetInt32());
        }
    }

    [Fact]
    public async Task A_normal_multi_page_pdf_still_passes()
    {
        var (user, _) = await NewUser("bomb-normal");

        var response = await Upload(user, DocumentSamples.Pdf(pages: 12), "mappe.pdf");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // ---------- stored attachments (bypassing the upload) ----------

    [Fact]
    public async Task A_bomb_placed_in_the_data_folder_is_refused_at_preview_download_and_archive_with_its_title()
    {
        var (user, userId) = await NewUser("bomb-stored");
        var uploaded = await Upload(user, DocumentSamples.Pdf(), "zeugnis.pdf", title: "Arbeitszeugnis Beispiel GmbH");
        Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        var attachmentId = (await uploaded.JsonAsync()).GetProperty("id").GetString();
        var created = await user.PostAsync("/api/applications", new { jobTitle = "Lead", company = "Firma", attachmentIds = new[] { attachmentId } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var appId = (await created.JsonAsync()).GetProperty("id").GetString();
        // An attachment from before the check, or from a restored backup: the file on disk is replaced by a bomb
        var stored = Assert.Single(Directory.GetFiles(Path.Combine(server.DataDir, "attachments", Guid.Parse(userId).ToString("N"))));
        await File.WriteAllBytesAsync(stored, PdfWithContent(Bomb.Value, "/FlateDecode"), Ct);

        foreach (var path in new[] { $"/api/applications/{appId}/dossier/preview", $"/api/applications/{appId}/dossier/download" })
        {
            var response = await user.GetAsync(path);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("attachment.too_much_data", await response.CodeAsync());
            Assert.Equal("Arbeitszeugnis Beispiel GmbH", (await response.JsonAsync()).GetProperty("params").GetProperty("title").GetString());
        }

        // Sending the application keeps its status and says that nothing was archived
        var sent = await user.PostAsync($"/api/applications/{appId}/status", new { status = "applied" });
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var json = await sent.JsonAsync();
        Assert.Equal("applied", json.GetProperty("status").GetString());
        Assert.Equal("archive.attachments_unavailable", json.GetProperty("archiveWarning").GetString());
    }

    [Fact]
    public async Task A_stored_pdf_with_a_gigantic_image_is_refused_at_preview()
    {
        var (user, userId) = await NewUser("bomb-stored-image");
        var uploaded = await Upload(user, DocumentSamples.Pdf(), "scan.pdf", title: "Scan");
        var attachmentId = (await uploaded.JsonAsync()).GetProperty("id").GetString();
        var created = await user.PostAsync("/api/applications", new { jobTitle = "Lead", company = "Firma", attachmentIds = new[] { attachmentId } });
        var appId = (await created.JsonAsync()).GetProperty("id").GetString();
        var stored = Assert.Single(Directory.GetFiles(Path.Combine(server.DataDir, "attachments", Guid.Parse(userId).ToString("N"))));
        await File.WriteAllBytesAsync(stored, PdfWithImage(60_000, 60_000), Ct);

        var response = await user.GetAsync($"/api/applications/{appId}/dossier/preview");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("attachment.image_too_large", await response.CodeAsync());
        Assert.Equal("Scan", (await response.JsonAsync()).GetProperty("params").GetProperty("title").GetString());
    }

    // ---------- the scanner itself ----------

    [Fact]
    public void A_typst_pdf_passes_and_its_unpacked_size_is_counted()
    {
        var result = PdfBudget.Check(DocumentSamples.Pdf(pages: 5));

        Assert.Equal(PdfBudgetVerdict.Ok, result.Verdict);
        Assert.InRange(result.UnpackedBytes, 1, 16L * 1024 * 1024);
    }

    [Fact]
    public void The_budget_holds_exactly_at_its_limit()
    {
        var pdf = PdfWithContent(ZlibOfZeros(10_000), "/FlateDecode");

        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check(pdf, 10_000, PdfBudget.MaxImagePixels).Verdict);
        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 9_999, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void The_budget_is_shared_by_all_streams_of_the_file()
    {
        // Two streams of 6,000 bytes each: each alone fits a budget of 10,000, both together do not
        var packed = ZlibOfZeros(6_000);
        var pdf = Build([CatalogObjects(contentRef: "4 0 R"), Stream(4, packed, "/FlateDecode"), Stream(5, packed, "/FlateDecode")]);

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 10_000, PdfBudget.MaxImagePixels).Verdict);
        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check(pdf, 12_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Theory]
    [InlineData("/FlateDecode")]
    [InlineData("/Fl")]
    [InlineData("/Fl#61teDecode")]
    [InlineData("[/FlateDecode]")]
    [InlineData("[ /Fl ]")]
    public void Every_spelling_of_flate_is_unpacked(string filter)
    {
        var pdf = PdfWithContent(ZlibOfZeros(5_000), filter);

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void A_filter_chain_counts_every_stage()
    {
        // Twice packed: 5,000 bytes in the second stage alone exceed 4,000, while the first stage is tiny
        var pdf = PdfWithContent(Zlib(ZlibOfZeros(5_000)), "[/FlateDecode /FlateDecode]");
        var once = PdfWithContent(Zlib(ZlibOfZeros(5_000)), "/FlateDecode");

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 4_000, PdfBudget.MaxImagePixels).Verdict);
        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check(once, 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void Ascii_filters_in_front_of_flate_are_undone_to_reach_the_packed_data()
    {
        var packed = ZlibOfZeros(5_000);
        var hex = Encoding.ASCII.GetBytes(Convert.ToHexString(packed) + ">");
        var pdf = PdfWithContent(hex, "[/AHx /Fl]");

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 4_000, PdfBudget.MaxImagePixels).Verdict);
        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check(pdf, 20_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void Ascii85_decodes_like_the_reference_example()
    {
        // "Man " -> "9jqo^"; "z" is four zero bytes; a final partial group carries its bytes
        Assert.Equal("Man \0\0\0\0Ma"u8.ToArray(), Read(new PdfBudget.Ascii85DecodeStream(new MemoryStream("9jqo^z9jn~>"u8.ToArray()))));
    }

    [Fact]
    public void Lzw_decodes_the_example_of_the_pdf_reference()
    {
        // ISO 32000-1, 7.4.4.2: "-----A---B" is coded as 80 0B 60 50 22 0C 0C 85 01
        byte[] coded = [0x80, 0x0B, 0x60, 0x50, 0x22, 0x0C, 0x0C, 0x85, 0x01];

        Assert.Equal("-----A---B"u8.ToArray(), Read(new PdfBudget.LzwDecodeStream(new MemoryStream(coded), earlyChange: 1)));
    }

    [Fact]
    public void Run_length_repeats_and_copies()
    {
        // 2 -> copy three bytes; 254 -> repeat the next byte 3 times; 128 -> end
        byte[] coded = [2, (byte)'a', (byte)'b', (byte)'c', 254, (byte)'x', 128, 0, (byte)'z'];

        Assert.Equal("abcxxx"u8.ToArray(), Read(new PdfBudget.RunLengthDecodeStream(new MemoryStream(coded))));
    }

    [Fact]
    public void Object_and_cross_reference_streams_count_like_any_other()
    {
        var packed = ZlibOfZeros(5_000);
        var objectStream = Build([CatalogObjects(contentRef: null), Stream(4, packed, "/FlateDecode", "/Type /ObjStm /N 1 /First 4")]);
        var xrefStream = Build([CatalogObjects(contentRef: null), Stream(4, packed, "/FlateDecode", "/Type /XRef /Size 5 /W [1 2 1]")]);

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(objectStream, 4_000, PdfBudget.MaxImagePixels).Verdict);
        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(xrefStream, 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void A_comment_between_dictionary_and_data_does_not_hide_the_stream()
    {
        var packed = ZlibOfZeros(5_000);
        var obj = Concat(Encoding.ASCII.GetBytes($"4 0 obj\n<< /Length {packed.Length} /Filter /FlateDecode >> % note\nstream\n"), packed, "\nendstream\nendobj\n"u8.ToArray());
        var pdf = Build([CatalogObjects(contentRef: "4 0 R"), obj]);

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void A_wrong_length_does_not_cut_the_data_short()
    {
        // The declared length covers only the first bytes; a reader that searches for "endstream" gets everything
        var packed = ZlibOfZeros(5_000);
        var obj = Concat("4 0 obj\n<< /Length 10 /Filter /FlateDecode >>\nstream\n"u8.ToArray(), packed, "\nendstream\nendobj\n"u8.ToArray());
        var pdf = Build([CatalogObjects(contentRef: "4 0 R"), obj]);

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void An_image_size_behind_a_reference_is_resolved()
    {
        var image = Concat("5 0 obj\n<< /Type /XObject /Subtype /Image /Width 9 0 R /Height 20000 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode /Length 4 >>\nstream\n"u8.ToArray(),
            [0xFF, 0xD8, 0xFF, 0xD9], "\nendstream\nendobj\n"u8.ToArray());
        var pdf = Build([CatalogObjects(contentRef: null), image, "9 0 obj\n20000\nendobj\n"u8.ToArray()]);

        var result = PdfBudget.Check(pdf);

        Assert.Equal(PdfBudgetVerdict.ImageTooLarge, result.Verdict);
        Assert.Equal(400_000_000, result.LargestImagePixels);
    }

    [Fact]
    public void An_image_whose_size_cannot_be_found_counts_like_content()
    {
        var packed = ZlibOfZeros(5_000);
        var image = Concat(Encoding.ASCII.GetBytes($"5 0 obj\n<< /Subtype /Image /Width 77 0 R /Height 77 0 R /Filter /FlateDecode /Length {packed.Length} >>\nstream\n"),
            packed, "\nendstream\nendobj\n"u8.ToArray());

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(Build([CatalogObjects(contentRef: null), image]), 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void Image_pixels_do_not_count_as_content_but_against_their_own_budget()
    {
        // A 1000 x 1000 grey image stored as packed pixels (like a screenshot): 1 MB unpacked, far above a content budget of 4,000 bytes
        var image = Stream(5, ZlibOfZeros(1_000_000), "/FlateDecode", "/Type /XObject /Subtype /Image /Width 1000 /Height 1000 /ColorSpace /DeviceGray /BitsPerComponent 8");
        var pdf = Build([CatalogObjects(contentRef: null, resources: "<< /XObject << /Im0 5 0 R >> >>"), image]);

        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check(pdf, 4_000, PdfBudget.MaxImagePixels).Verdict);
        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 4_000, PdfBudget.MaxImagePixels, maxImageDataBytes: 500_000).Verdict);
    }

    [Fact]
    public void An_image_that_unpacks_to_more_than_its_declared_size_is_a_bomb()
    {
        // 10 x 10 pixels cannot be 300 MB
        var image = Stream(5, Bomb.Value, "/FlateDecode", "/Type /XObject /Subtype /Image /Width 10 /Height 10 /ColorSpace /DeviceGray /BitsPerComponent 8");

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(Build([CatalogObjects(contentRef: null), image])).Verdict);
    }

    [Fact]
    public void A_page_content_stream_that_calls_itself_an_image_is_counted_as_content()
    {
        // Labelled as an image of 100 x 100 (allowance about 100 KB), but the page names it as its contents: the renderer unpacks it
        var content = Stream(4, ZlibOfZeros(5_000), "/FlateDecode", "/Subtype /Image /Width 100 /Height 100 /BitsPerComponent 8");
        var pdf = Build([CatalogObjects(contentRef: "4 0 R"), content]);

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void Page_contents_named_inside_an_object_stream_are_found()
    {
        // The page dictionary lives in a packed object stream; its content stream is labelled as an image
        var objects = "3 0 << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >>"u8.ToArray();
        var objectStream = Stream(6, Zlib(objects), "/FlateDecode", "/Type /ObjStm /N 1 /First 4");
        var content = Stream(4, ZlibOfZeros(5_000), "/FlateDecode", "/Subtype /Image /Width 100 /Height 100 /BitsPerComponent 8");
        var catalog = "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n"u8.ToArray();

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(Build([catalog, objectStream, content]), 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void Contents_behind_an_array_that_cannot_be_traced_remove_the_image_exemption()
    {
        // /Contents points at object 8, which is nowhere in the file (it could sit in an object stream): no stream may count as an image
        var image = Stream(5, ZlibOfZeros(5_000), "/FlateDecode", "/Subtype /Image /Width 100 /Height 100 /BitsPerComponent 8");
        var pdf = Build([CatalogObjects(contentRef: "8 0 R"), image]);

        Assert.Equal(PdfBudgetVerdict.TooMuchData, PdfBudget.Check(pdf, 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void An_image_at_the_pixel_limit_passes_and_one_above_it_does_not()
    {
        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check(PdfWithImage(10_000, 10_000)).Verdict);
        Assert.Equal(PdfBudgetVerdict.ImageTooLarge, PdfBudget.Check(PdfWithImage(10_000, 10_001)).Verdict);
    }

    [Fact]
    public void An_inline_image_in_the_content_is_checked_by_its_declared_size()
    {
        var content = Zlib("q 100 0 0 100 0 0 cm\nBI /W 20000 /H 20000 /CS /G /BPC 8 /F /DCT ID \xFF\xD8\xFF\xD9 EI Q\n"u8.ToArray());
        var small = Zlib("q BI /W 20 /H 20 /CS /G /BPC 8 ID 0123 EI Q\n"u8.ToArray());

        Assert.Equal(PdfBudgetVerdict.ImageTooLarge, PdfBudget.Check(PdfWithContent(content, "/FlateDecode")).Verdict);
        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check(PdfWithContent(small, "/FlateDecode")).Verdict);
    }

    [Fact]
    public void Encryption_is_recognised_in_a_trailer_in_a_cross_reference_stream_and_as_a_crypt_filter()
    {
        // 3 bytes packed into about a dozen: measured they are nothing, estimated (x 1032) they exceed a budget of 4,000
        var packed = Zlib([1, 2, 3]);
        var plain = PdfWithContent(packed, "/FlateDecode");
        var xref = Build([CatalogObjects(contentRef: "4 0 R"), Stream(4, packed, "/FlateDecode"), Stream(5, Zlib([0]), "/FlateDecode", "/Type /XRef /Encrypt 9 0 R")]);
        var crypt = PdfWithContent(packed, "[/Crypt /FlateDecode]");
        var trailer = Build([CatalogObjects(contentRef: "4 0 R"), Stream(4, packed, "/FlateDecode")], trailerExtra: "/Encr#79pt 9 0 R");

        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check(plain, 4_000, PdfBudget.MaxImagePixels).Verdict);
        Assert.Equal(PdfBudgetVerdict.Encrypted, PdfBudget.Check(xref, 4_000, PdfBudget.MaxImagePixels).Verdict);
        Assert.Equal(PdfBudgetVerdict.Encrypted, PdfBudget.Check(crypt, 4_000, PdfBudget.MaxImagePixels).Verdict);
        Assert.Equal(PdfBudgetVerdict.Encrypted, PdfBudget.Check(trailer, 4_000, PdfBudget.MaxImagePixels).Verdict);
    }

    [Fact]
    public void An_encrypted_stream_counts_with_the_worst_case_of_its_filters()
    {
        byte[] packed = new byte[1_000];
        long Estimate(string filter) => PdfBudget.Check(EncryptedPdf([.. CertificateFrame(contents: "5 0 R"), new PdfObject(5, $"/Filter {filter}", packed)])).UnpackedBytes;

        Assert.Equal(1_000 * PdfBudget.MaxFlateRatio, Estimate("/FlateDecode"));
        Assert.Equal(1_000 * PdfBudget.MaxLzwRatio, Estimate("/LZWDecode"));
        Assert.Equal(1_000 * PdfBudget.MaxRunLengthRatio, Estimate("/RunLengthDecode"));
        // Every stage counts: 4,000 bytes after ASCII85, then 4,000 x 1032 after Flate
        Assert.Equal(4_000 + 4_000 * PdfBudget.MaxFlateRatio, Estimate("[/A85 /Fl]"));
        Assert.Equal(501 + 501 * PdfBudget.MaxFlateRatio, Estimate("[/AHx /Fl]"));
        Assert.Equal(PdfBudgetVerdict.Encrypted, PdfBudget.Check(EncryptedPdf([.. CertificateFrame(contents: "5 0 R"), new PdfObject(5, "/Filter [/LZWDecode /FlateDecode]", packed)])).Verdict);
        Assert.Equal(PdfBudgetVerdict.Encrypted, PdfBudget.Check(EncryptedPdf([.. CertificateFrame(contents: "5 0 R"), new PdfObject(5, "/Filter [/RL /Fl]", packed)])).Verdict);
    }

    [Fact]
    public void A_typical_protected_certificate_stays_within_the_estimate_and_the_limit_is_where_it_says()
    {
        // Two pages of text, a logo, two embedded font subsets of 60 KB and a scanned signature stored as packed pixels (30 KB): the
        // packed streams that count come to about 150 KB, estimated at 1032:1 that is about 155 MB of the 256 MB
        var certificate = ProtectedCertificate(fontBytes: 60_000, signatureBytes: 30_000);
        var result = PdfBudget.Check(certificate);
        Assert.Equal(PdfBudgetVerdict.Ok, result.Verdict);
        Assert.InRange(result.UnpackedBytes, 100L * 1024 * 1024, 200L * 1024 * 1024);

        // The same with its pages inside an (unreadable) object stream: the images lose their exemption and count too, still within
        var withObjectStream = ProtectedCertificate(fontBytes: 60_000, signatureBytes: 30_000, objectStream: true);
        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check(withObjectStream).Verdict);

        // About 254 KB of packed data is where an encrypted file ends (256 MB / 1032)
        Assert.Equal(PdfBudgetVerdict.Encrypted, PdfBudget.Check(ProtectedCertificate(fontBytes: 140_000, signatureBytes: 0)).Verdict);
    }

    [Fact]
    public void An_encrypted_image_is_held_to_its_declared_pixels()
    {
        var image = new PdfObject(8, "/Type /XObject /Subtype /Image /Width 60000 /Height 60000 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode", [0xFF, 0xD8, 0xFF, 0xD9]);

        Assert.Equal(PdfBudgetVerdict.ImageTooLarge, PdfBudget.Check(EncryptedPdf([.. CertificateFrame(contents: null), image])).Verdict);
    }

    [Fact]
    public void Damaged_packed_data_is_counted_until_the_damage_and_does_not_throw()
    {
        var packed = ZlibOfZeros(5_000);
        packed[packed.Length / 2] ^= 0xFF;

        var result = PdfBudget.Check(PdfWithContent(packed, "/FlateDecode"));

        Assert.Equal(PdfBudgetVerdict.Ok, result.Verdict);
    }

    [Fact]
    public void Garbage_and_a_bare_header_pass_the_scanner_and_are_left_to_the_reader()
    {
        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check("%PDF-1.4 nothing but a header"u8.ToArray()).Verdict);
        Assert.Equal(PdfBudgetVerdict.Ok, PdfBudget.Check("%PDF-1.4\n1 0 obj << /A [[[[[[ (unclosed \n 2 0 obj << >> stream\n"u8.ToArray()).Verdict);
    }

    // ---------- helpers ----------

    private async Task<(TestClient User, string UserId)> NewUser(string name)
    {
        var admin = await server.AdminAsync();
        return await server.UserAsync(admin, name);
    }

    private static async Task<HttpResponseMessage> Upload(TestClient client, byte[] content, string name, string? title = null)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", name);
        if (title is not null) form.Add(new StringContent(title), "title");
        return await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/attachments") { Content = form });
    }

    private static byte[] Read(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>zlib of <paramref name="count"/> zero bytes, packed piece by piece (the zeros are never in memory at once).</summary>
    private static byte[] ZlibOfZeros(long count)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var zeros = new byte[1024 * 1024];
            for (var left = count; left > 0; left -= zeros.Length) zlib.Write(zeros, 0, (int)Math.Min(zeros.Length, left));
        }
        return output.ToArray();
    }

    private static byte[] Zlib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(data);
        return output.ToArray();
    }

    private static byte[] PdfWithContent(byte[] content, string filter) =>
        Build([CatalogObjects(contentRef: "4 0 R"), Stream(4, content, filter)]);

    private static byte[] PdfWithImage(int width, int height)
    {
        // A JPEG of nothing but its markers: tiny in the file, width x height pixels in a decoder
        var image = Concat(Encoding.ASCII.GetBytes($"5 0 obj\n<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /DCTDecode /Length 4 >>\nstream\n"),
            [0xFF, 0xD8, 0xFF, 0xD9], "\nendstream\nendobj\n"u8.ToArray());
        var content = Zlib("q 100 0 0 100 0 0 cm /Im0 Do Q\n"u8.ToArray());
        return Build([CatalogObjects(contentRef: "4 0 R", resources: "<< /XObject << /Im0 5 0 R >> >>"), Stream(4, content, "/FlateDecode"), image]);
    }

    private static byte[] CatalogObjects(string? contentRef, string resources = "<< >>") => Encoding.ASCII.GetBytes(
        "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n"
        + "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n"
        + $"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources {resources}{(contentRef is null ? "" : " /Contents " + contentRef)} >>\nendobj\n");

    private static byte[] Stream(int number, byte[] data, string filter, string extra = "") =>
        Concat(Encoding.ASCII.GetBytes($"{number} 0 obj\n<< /Length {data.Length} /Filter {filter} {extra} >>\nstream\n"), data, "\nendstream\nendobj\n"u8.ToArray());

    /// <summary>A PDF of the given object bytes with a correct cross-reference table, so a real reader opens it.</summary>
    private static byte[] Build(IReadOnlyList<byte[]> objects, string trailerExtra = "")
    {
        using var pdf = new MemoryStream();
        pdf.Write("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n"u8);
        var offsets = new SortedDictionary<int, long>();
        foreach (var obj in objects)
        {
            // Every "N 0 obj" in the piece gets its offset
            var text = Encoding.Latin1.GetString(obj);
            var start = pdf.Position;
            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(text, @"(?m)^(\d+) 0 obj"))
            {
                offsets[int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)] = start + match.Index;
            }
            pdf.Write(obj);
        }
        var size = offsets.Keys.Max() + 1;
        var xref = pdf.Position;
        var table = new StringBuilder($"xref\n0 {size}\n0000000000 65535 f \n");
        for (var n = 1; n < size; n++) table.Append(offsets.TryGetValue(n, out var at) ? $"{at:D10} 00000 n \n" : "0000000000 65535 f \n");
        table.Append($"trailer\n<< /Size {size} /Root 1 0 R {trailerExtra} >>\nstartxref\n{xref}\n%%EOF\n");
        pdf.Write(Encoding.ASCII.GetBytes(table.ToString()));
        return pdf.ToArray();
    }

    private static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(p => p)];

    // ---------- encrypted test files (standard security handler, revision 3, RC4 128 bit, empty user password) ----------

    /// <summary>One object of a test file; with <see cref="Data"/> it is a stream whose data gets encrypted.</summary>
    private sealed record PdfObject(int Number, string Body, byte[]? Data = null);

    private static IEnumerable<PdfObject> CertificateFrame(string? contents) =>
    [
        new(1, "<< /Type /Catalog /Pages 2 0 R >>"),
        new(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
        new(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 7 0 R >> >>{(contents is null ? "" : " /Contents " + contents)} >>"),
        new(7, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
    ];

    /// <summary>
    /// A two-page certificate as an office program writes it when "protected against editing": text, a logo, optionally embedded font
    /// subsets and a scanned signature (stand-ins of the given packed size), optionally an object stream.
    /// </summary>
    private static byte[] ProtectedCertificate(int fontBytes = 0, int signatureBytes = 0, bool objectStream = false, bool aes = false)
    {
        var random = new Random(4711);
        byte[] Noise(int length) { var bytes = new byte[length]; random.NextBytes(bytes); return bytes; }
        var logo = new byte[120 * 40];
        for (var i = 0; i < logo.Length; i++) logo[i] = (byte)(i % 120 * 2);

        var objects = new List<PdfObject>
        {
            new(1, "<< /Type /Catalog /Pages 2 0 R >>"),
            new(2, "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>"),
            new(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 5 0 R /Resources << /Font << /F1 7 0 R >> /XObject << /Im0 8 0 R >> >> >>"),
            new(4, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 6 0 R /Resources << /Font << /F1 7 0 R >> >> >>"),
            new(5, "/Filter /FlateDecode", Zlib("q 120 0 0 40 72 740 cm /Im0 Do Q BT /F1 24 Tf 72 680 Td (Zeugnis Seite 1) Tj ET"u8.ToArray())),
            new(6, "/Filter /FlateDecode", Zlib("BT /F1 24 Tf 72 680 Td (Zeugnis Seite 2) Tj ET"u8.ToArray())),
            new(7, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"),
            new(8, "/Type /XObject /Subtype /Image /Width 120 /Height 40 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode", Zlib(logo)),
        };
        if (signatureBytes > 0) objects.Add(new(9, "/Type /XObject /Subtype /Image /Width 1200 /Height 400 /ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode", Noise(signatureBytes)));
        if (fontBytes > 0)
        {
            objects.Add(new(10, $"/Length1 {fontBytes * 2} /Filter /FlateDecode", Noise(fontBytes)));
            objects.Add(new(11, $"/Length1 {fontBytes * 2} /Filter /FlateDecode", Noise(fontBytes)));
        }
        if (objectStream) objects.Add(new(12, "/Type /ObjStm /N 1 /First 6 /Filter /FlateDecode", Noise(300)));
        return EncryptedPdf(objects, aes);
    }

    private static readonly byte[] PasswordPadding = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");

    /// <summary>
    /// Encrypts the stream data of the objects the way ISO 32000-1, 7.6.3 describes it (algorithms 1, 2, 3 and 5): revision 3 with RC4
    /// 128 bit, or with <paramref name="aes"/> revision 4 with AES 128 bit (crypt filter AESV2), both with an empty user password (anyone
    /// can open it) and an owner password (needed only to lift the restrictions).
    /// </summary>
    private static byte[] EncryptedPdf(IEnumerable<PdfObject> objects, bool aes = false, string ownerPassword = "owner-secret")
    {
        const int permissions = -3904; // printing allowed, changing and copying not
        var id = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");

        // Algorithm 3: the O entry
        var ownerKey = Md5(Pad(ownerPassword));
        for (var i = 0; i < 50; i++) ownerKey = Md5(ownerKey);
        var owner = Rc4Rounds(ownerKey, Pad(""));

        // Algorithm 2: the file key
        var key = Md5(Concat(Pad(""), owner, BitConverter.GetBytes(permissions), id));
        for (var i = 0; i < 50; i++) key = Md5(key);

        // Algorithm 5: the U entry
        var user = Concat(Rc4Rounds(key, Md5(Concat(PasswordPadding, id))), new byte[16]);

        var parts = new List<byte[]>();
        foreach (var obj in objects)
        {
            if (obj.Data is null)
            {
                parts.Add(Encoding.ASCII.GetBytes($"{obj.Number} 0 obj\n{obj.Body}\nendobj\n"));
                continue;
            }
            // Algorithm 1: one key per object; AES adds "sAlT" and puts a random IV in front of the CBC data
            byte[] objectNumber = [(byte)obj.Number, (byte)(obj.Number >> 8), (byte)(obj.Number >> 16), 0, 0];
            var objectKey = Md5(aes ? Concat(key, objectNumber, "sAlT"u8.ToArray()) : Concat(key, objectNumber));
            var encrypted = aes ? AesCbc(objectKey, obj.Data) : Rc4(objectKey, obj.Data);
            parts.Add(Concat(Encoding.ASCII.GetBytes($"{obj.Number} 0 obj\n<< {obj.Body} /Length {encrypted.Length} >>\nstream\n"), encrypted, "\nendstream\nendobj\n"u8.ToArray()));
        }
        var handler = aes
            ? "/V 4 /R 4 /Length 128 /CF << /StdCF << /CFM /AESV2 /AuthEvent /DocOpen /Length 16 >> >> /StmF /StdCF /StrF /StdCF"
            : "/V 2 /R 3 /Length 128";
        parts.Add(Encoding.ASCII.GetBytes($"99 0 obj\n<< /Filter /Standard {handler} /P {permissions} /O <{Convert.ToHexString(owner)}> /U <{Convert.ToHexString(user)}> >>\nendobj\n"));
        var hexId = Convert.ToHexString(id);
        return Build(parts, trailerExtra: $"/Encrypt 99 0 R /ID [<{hexId}> <{hexId}>]");
    }

    private static byte[] Pad(string password)
    {
        var bytes = Encoding.Latin1.GetBytes(password);
        return [.. bytes.Take(32), .. PasswordPadding.Take(32 - Math.Min(32, bytes.Length))];
    }

    // MD5 and RC4 are what this format prescribes; they protect nothing here, the test only has to write what readers expect
#pragma warning disable CA5351
    private static byte[] Md5(byte[] data) => System.Security.Cryptography.MD5.HashData(data);
#pragma warning restore CA5351

    /// <summary>RC4 with the key, then 19 more times with the key XOR 1..19 (revision 3).</summary>
    private static byte[] Rc4Rounds(byte[] key, byte[] data)
    {
        var result = Rc4(key, data);
        for (var round = 1; round <= 19; round++) result = Rc4([.. key.Select(b => (byte)(b ^ round))], result);
        return result;
    }

    private static byte[] AesCbc(byte[] key, byte[] data)
    {
        using var cipher = System.Security.Cryptography.Aes.Create();
        cipher.Key = key;
        var iv = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        return Concat(iv, cipher.EncryptCbc(data, iv, System.Security.Cryptography.PaddingMode.PKCS7));
    }

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
        }
        var output = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        {
            i = (i + 1) & 0xFF;
            j = (j + s[i]) & 0xFF;
            (s[i], s[j]) = (s[j], s[i]);
            output[n] = (byte)(data[n] ^ s[(s[i] + s[j]) & 0xFF]);
        }
        return output;
    }

}
