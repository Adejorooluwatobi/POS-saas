using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using POS.AI.Configuration;
using POS.AI.Documents;
using POS.AI.Storage;
using POS.Domain.Entities;
using POS.Domain.Interfaces;
using POS.Domain.Repositories;
using Xunit;

namespace POS.Test.AI;

public class PosAiDocumentStorageTests
{
    [Fact]
    public void PosAi_DocumentExtractor_ParsesCsvWithHeadersAndRowCount()
    {
        var extractor = new AiDocumentExtractorService();
        var csv = "Product,SKU,Quantity,UnitCost,ExpiryDate\nFanta 50cl,SKU-DAI-FAN-693,120,390,2027-08-01\nPeak Milk,SKU-DAI-MLK-101,60,850,2027-05-15\n";
        var bytes = Encoding.UTF8.GetBytes(csv);

        var res = extractor.Extract("supplier-delivery.csv", "text/csv", bytes);

        res.Kind.Should().Be("Csv");
        res.IsImage.Should().BeFalse();
        res.RequiresMultimodalVision.Should().BeFalse();
        res.RowOrPageCount.Should().Be(3);
        res.ExtractedText.Should().Contain("Fanta 50cl").And.Contain("Peak Milk");
    }

    [Fact]
    public void PosAi_DocumentExtractor_ParsesRealDocxZipParagraphsAndTables()
    {
        // Build a valid in-memory .docx ZIP containing word/document.xml with a paragraph and a table
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("word/document.xml");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("""
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                  <w:body>
                    <w:p><w:r><w:t>Supplier Waybill #WB-902</w:t></w:r></w:p>
                    <w:tbl>
                      <w:tr>
                        <w:tc><w:p><w:r><w:t>Item</w:t></w:r></w:p></w:tc>
                        <w:tc><w:p><w:r><w:t>Qty</w:t></w:r></w:p></w:tc>
                      </w:tr>
                      <w:tr>
                        <w:tc><w:p><w:r><w:t>Fanta</w:t></w:r></w:p></w:tc>
                        <w:tc><w:p><w:r><w:t>250</w:t></w:r></w:p></w:tc>
                      </w:tr>
                    </w:tbl>
                  </w:body>
                </w:document>
                """);
        }

        var extractor = new AiDocumentExtractorService();
        var res = extractor.Extract("waybill.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", ms.ToArray());

        res.Kind.Should().Be("Docx");
        res.RequiresMultimodalVision.Should().BeFalse();
        res.ExtractedText.Should().Contain("Supplier Waybill #WB-902");
        res.ExtractedText.Should().Contain("| Fanta | 250 |");
    }

    [Fact]
    public void PosAi_DocumentExtractor_DetectsScannedPdfAndImageTypesCleanly()
    {
        var extractor = new AiDocumentExtractorService();

        var imgRes = extractor.Extract("invoice.png", "image/png", [137, 80, 78, 71]);
        imgRes.Kind.Should().Be("Image");
        imgRes.IsImage.Should().BeTrue();
        imgRes.RequiresMultimodalVision.Should().BeTrue();

        // A PDF with no extractable digital text should automatically flag RequiresMultimodalVision = true for Gemini Vision
        var scannedPdfRes = extractor.Extract("scanned-waybill.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%%EOF"));
        scannedPdfRes.Kind.Should().Be("Pdf");
        scannedPdfRes.RequiresMultimodalVision.Should().BeTrue();
    }

    [Fact]
    public void PosAi_CloudinaryStorage_RoutesImageVsRawAndComputesValidSha1Signature()
    {
        CloudinaryAiFileStorageProvider.ResolveCloudinaryResourceType("image/jpeg", "photo.jpg").Should().Be("image");
        CloudinaryAiFileStorageProvider.ResolveCloudinaryResourceType("image/png", "shelf.png").Should().Be("image");
        CloudinaryAiFileStorageProvider.ResolveCloudinaryResourceType("application/pdf", "invoice.pdf").Should().Be("raw");
        CloudinaryAiFileStorageProvider.ResolveCloudinaryResourceType("text/csv", "stock.csv").Should().Be("raw");
        CloudinaryAiFileStorageProvider.ResolveCloudinaryResourceType("application/vnd.openxmlformats-officedocument.wordprocessingml.document", "memo.docx").Should().Be("raw");

        // Verify deterministic Cloudinary SHA-1 signature (official Cloudinary signing spec: sorted key=value joined by & + api_secret)
        var sig = CloudinaryAiFileStorageProvider.ComputeCloudinarySignature(
            new Dictionary<string, string>
            {
                ["timestamp"] = "1315060510",
                ["public_id"] = "sample_image",
                ["eager"] = "w_400,h_300,c_pad|w_260,h_200,c_crop"
            },
            "abcd");

        sig.Should().Be("bfd09f95f331f558cbd1320e67aa8d488770583e");
    }

    [Fact]
    public async Task PosAi_AttachmentStorage_EnforcesStrictPerUserDownloadPrivacy()
    {
        var userAId = Guid.NewGuid();
        var userBId = Guid.NewGuid();
        var store = new List<AiChatAttachment>();

        var repo = Substitute.For<IAiChatAttachmentRepository>();
        repo.GetQueryable().Returns(_ => store.AsQueryable());
        repo.AddAsync(Arg.Any<AiChatAttachment>()).Returns(ci => { store.Add(ci.Arg<AiChatAttachment>()); return Task.CompletedTask; });

        var ctxA = Substitute.For<ITenantContext>();
        ctxA.UserId.Returns(userAId);
        ctxA.TenantId.Returns(Guid.NewGuid());

        var ctxB = Substitute.For<ITenantContext>();
        ctxB.UserId.Returns(userBId);
        ctxB.TenantId.Returns(ctxA.TenantId);

        var opts = Options.Create(new AiSettings());
        var uow = Substitute.For<IUnitOfWork>();
        var httpFactory = Substitute.For<IHttpClientFactory>();

        var providerA = new CloudinaryAiFileStorageProvider(httpFactory, repo, ctxA, uow, opts, NullLogger<CloudinaryAiFileStorageProvider>.Instance);
        var providerB = new CloudinaryAiFileStorageProvider(httpFactory, repo, ctxB, uow, opts, NullLogger<CloudinaryAiFileStorageProvider>.Instance);

        var csvBytes = Encoding.UTF8.GetBytes("Product,Qty\nFanta,100\n");
        var saved = await providerA.SaveAttachmentAsync("stock.csv", "text/csv", csvBytes, "Product,Qty");

        saved.Should().NotBeNull();
        saved!.FileName.Should().Be("stock.csv");

        // User B must NOT be able to download User A's attachment
        var bDownload = await providerB.DownloadAttachmentAsync(saved.Id);
        bDownload.Should().BeNull();

        // User A CAN download their own attachment byte-for-byte
        var aDownload = await providerA.DownloadAttachmentAsync(saved.Id);
        aDownload.Should().NotBeNull();
        aDownload!.Value.FileName.Should().Be("stock.csv");
        aDownload.Value.Bytes.Should().BeEquivalentTo(csvBytes);
    }
}
