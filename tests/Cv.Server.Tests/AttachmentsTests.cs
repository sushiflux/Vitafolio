// Copyright (c) 2026 SushiFlux
// Licensed under the AGPL-3.0-only.

using System.Net;
using System.Net.Http.Headers;
using Cv.Server.Data;
using Cv.Server.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cv.Server.Tests;

public sealed class AttachmentsTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task Unauthenticated_request_is_rejected()
    {
        var anon = server.Client();
        var response = await anon.GetAsync("/api/attachments");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Upload_list_download_update_and_delete_attachment()
    {
        var admin = await server.AdminAsync();
        var (user, _) = await server.UserAsync(admin, "attachuser1");

        // 1. Initial list empty
        var initialRes = await user.GetAsync("/api/attachments");
        Assert.Equal(HttpStatusCode.OK, initialRes.StatusCode);
        var initialList = await initialRes.JsonAsync();
        Assert.Empty(initialList.EnumerateArray().ToList());

        // 2. Upload sample PDF
        byte[] samplePdf = DocumentSamples.Pdf();
        using var pdfContent = new MultipartFormDataContent();
        var filePart = new ByteArrayContent(samplePdf);
        filePart.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        pdfContent.Add(filePart, "file", "Zeugnis.pdf");
        pdfContent.Add(new StringContent("Arbeitszeugnis 2025"), "title");
        pdfContent.Add(new StringContent("Zeugnis"), "category");

        var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/attachments") { Content = pdfContent };
        var uploadRes = await user.SendAsync(uploadReq);
        Assert.Equal(HttpStatusCode.Created, uploadRes.StatusCode);

        var uploaded = await uploadRes.JsonAsync();
        var attachmentId = uploaded.GetProperty("id").GetString()!;
        Assert.Equal("Arbeitszeugnis 2025", uploaded.GetProperty("title").GetString());
        Assert.Equal("Zeugnis.pdf", uploaded.GetProperty("fileName").GetString());
        Assert.Equal("application/pdf", uploaded.GetProperty("contentType").GetString());

        // 3. Download file
        var downloadRes = await user.GetAsync($"/api/attachments/{attachmentId}/file");
        Assert.Equal(HttpStatusCode.OK, downloadRes.StatusCode);
        Assert.Equal("application/pdf", downloadRes.Content.Headers.ContentType?.MediaType);
        var downloadedBytes = await downloadRes.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(samplePdf, downloadedBytes);

        // 4. Update title and category
        var updateRes = await user.PutAsync($"/api/attachments/{attachmentId}", new
        {
            title = "Qualifiziertes Arbeitszeugnis 2025",
            category = "Arbeitszeugnis"
        });
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updated = await updateRes.JsonAsync();
        Assert.Equal("Qualifiziertes Arbeitszeugnis 2025", updated.GetProperty("title").GetString());
        Assert.Equal("Arbeitszeugnis", updated.GetProperty("category").GetString());

        // 5. Delete attachment
        var deleteRes = await user.DeleteAsync($"/api/attachments/{attachmentId}");
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        // 6. After deletion: 404
        var afterDeleteRes = await user.GetAsync($"/api/attachments/{attachmentId}/file");
        Assert.Equal(HttpStatusCode.NotFound, afterDeleteRes.StatusCode);
    }

    [Fact]
    public async Task Dossier_with_attachment_renders_in_application()
    {
        var admin = await server.AdminAsync();
        var (user, _) = await server.UserAsync(admin, "attachuser2");

        // Upload a valid 1x1 PNG attachment
        byte[] pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        using var pngContent = new MultipartFormDataContent();
        var filePart = new ByteArrayContent(pngBytes);
        filePart.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        pngContent.Add(filePart, "file", "Zertifikat.png");
        pngContent.Add(new StringContent("Zertifikat Cloud Architect"), "title");

        var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/api/attachments") { Content = pngContent };
        var uploadRes = await user.SendAsync(uploadReq);
        Assert.Equal(HttpStatusCode.Created, uploadRes.StatusCode);
        var attachment = await uploadRes.JsonAsync();
        var attachmentId = Guid.Parse(attachment.GetProperty("id").GetString()!);

        // Create application with that attachment selected
        var appRes = await user.PostAsync("/api/applications", new
        {
            jobTitle = "Lead Architect",
            company = "Cloud Corp",
            status = "draft",
            attachmentIds = new[] { attachmentId }
        });
        Assert.Equal(HttpStatusCode.Created, appRes.StatusCode);
        var app = await appRes.JsonAsync();
        var appId = app.GetProperty("id").GetString()!;
        var returnedAttachments = app.GetProperty("attachmentIds").EnumerateArray().ToList();
        Assert.Single(returnedAttachments);
        Assert.Equal(attachmentId.ToString(), returnedAttachments[0].GetString());

        // Preview dossier PDF includes attachments without error
        var previewRes = await user.GetAsync($"/api/applications/{appId}/dossier/preview");
        Assert.Equal(HttpStatusCode.OK, previewRes.StatusCode);
        Assert.Equal("application/pdf", previewRes.Content.Headers.ContentType?.MediaType);
        var pdfBytes = await previewRes.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.True(pdfBytes.Length > 100);
    }

    [Fact]
    public async Task An_attachment_path_pointing_at_another_accounts_file_is_treated_as_missing_and_never_deletes_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var admin = await server.AdminAsync();
        var (victim, _) = await server.UserAsync(admin, "attach-victim");
        var (thief, _) = await server.UserAsync(admin, "attach-thief");
        var victimId = Guid.Parse((await (await Upload(victim, DocumentSamples.Pdf(), "zeugnis.pdf", "Zeugnis des Opfers")).JsonAsync()).GetProperty("id").GetString()!);
        var thiefId = Guid.Parse((await (await Upload(thief, DocumentSamples.Pdf(), "eigen.pdf", "Eigene Anlage")).JsonAsync()).GetProperty("id").GetString()!);

        // Inside the attachments folder, so only the owner rule can catch it (what a crafted backup could do)
        string victimPath;
        using (var scope = server.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            victimPath = (await db.Attachments.SingleAsync(a => a.Id == victimId, ct)).StoragePath;
            var stolen = await db.Attachments.SingleAsync(a => a.Id == thiefId, ct);
            stolen.StoragePath = victimPath;
            await db.SaveChangesAsync(ct);
        }
        Assert.StartsWith("attachments/", victimPath, StringComparison.Ordinal);
        var victimFile = Path.Combine(server.DataDir, victimPath);

        // Download: like a missing file
        Assert.Equal(HttpStatusCode.NotFound, (await thief.GetAsync($"/api/attachments/{thiefId}/file")).StatusCode);

        // Dossier: the attachment is reported as not included (note page, no snapshot), the other account's file is not embedded
        var app = await (await thief.PostAsync("/api/applications", new { jobTitle = "Lead", company = "Firma", attachmentIds = new[] { thiefId } })).JsonAsync();
        var appId = app.GetProperty("id").GetString();
        var preview = await thief.GetAsync($"/api/applications/{appId}/dossier/preview");
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Contains("konnte nicht eingebunden werden", PdfText.All(await preview.Content.ReadAsByteArrayAsync(ct)));
        var sent = await (await thief.PostAsync($"/api/applications/{appId}/status", new { status = "applied" })).JsonAsync();
        Assert.Equal("archive.attachments_unavailable", sent.GetProperty("archiveWarning").GetString());

        // Deleting the row removes the row only; the victim keeps the file and can still download it
        Assert.Equal(HttpStatusCode.NoContent, (await thief.DeleteAsync($"/api/attachments/{thiefId}")).StatusCode);
        Assert.True(File.Exists(victimFile));
        Assert.Equal(HttpStatusCode.OK, (await victim.GetAsync($"/api/attachments/{victimId}/file")).StatusCode);
    }

    private static async Task<HttpResponseMessage> Upload(TestClient client, byte[] content, string name, string title)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "file", name);
        form.Add(new StringContent(title), "title");
        var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/attachments") { Content = form });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return response;
    }
}
