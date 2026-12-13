using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace POS.AI.Documents;

public record AiExtractedDocumentResult(
    string FileName,
    string ContentType,
    string Kind, // "Image" | "Csv" | "Docx" | "Pdf" | "Text" | "Unsupported"
    bool IsImage,
    bool RequiresMultimodalVision,
    string? ExtractedText,
    string PreviewSnippet,
    int? RowOrPageCount
);

public interface IAiDocumentExtractorService
{
    AiExtractedDocumentResult Extract(string fileName, string contentType, byte[] fileBytes);
}

public class AiDocumentExtractorService : IAiDocumentExtractorService
{
    private const int MaxPromptChars = 12000;

    public AiExtractedDocumentResult Extract(string fileName, string contentType, byte[] fileBytes)
    {
        var safeName = string.IsNullOrWhiteSpace(fileName) ? "uploaded-file" : Path.GetFileName(fileName.Trim());
        var ext = Path.GetExtension(safeName).ToLowerInvariant();
        var mime = (contentType ?? string.Empty).Trim().ToLowerInvariant();

        // 1. Images (.jpg, .png, .webp, .gif)
        if (mime.StartsWith("image/") || ext is ".jpg" or ".jpeg" or ".png" or ".webp")
        {
            var resolvedMime = mime.StartsWith("image/")
                ? mime
                : (ext == ".png" ? "image/png" : (ext == ".webp" ? "image/webp" : "image/jpeg"));

            return new AiExtractedDocumentResult(
                FileName: safeName,
                ContentType: resolvedMime,
                Kind: "Image",
                IsImage: true,
                RequiresMultimodalVision: true,
                ExtractedText: null,
                PreviewSnippet: $"Image uploaded ({safeName})",
                RowOrPageCount: 1);
        }

        // 2. CSV / Plain Text (.csv, .txt)
        if (ext is ".csv" or ".txt" || mime is "text/csv" or "text/plain" or "application/vnd.ms-excel")
        {
            var rawText = Encoding.UTF8.GetString(fileBytes).TrimStart('\uFEFF');
            var lines = rawText.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
            var isCsv = ext == ".csv" || mime.Contains("csv");
            var formatted = TruncateText(rawText, MaxPromptChars, out var wasTruncated);
            if (wasTruncated)
            {
                formatted += $"\n...[truncated for AI context; total lines in file: {lines.Length}]";
            }

            return new AiExtractedDocumentResult(
                FileName: safeName,
                ContentType: isCsv ? "text/csv" : "text/plain",
                Kind: isCsv ? "Csv" : "Text",
                IsImage: false,
                RequiresMultimodalVision: false,
                ExtractedText: formatted,
                PreviewSnippet: BuildSnippet(formatted),
                RowOrPageCount: lines.Length);
        }

        // 3. Word Document (.docx — native .NET ZipArchive + word/document.xml)
        if (ext == ".docx" || mime.Contains("wordprocessingml"))
        {
            var extracted = ExtractDocxText(fileBytes);
            var formatted = TruncateText(extracted, MaxPromptChars, out var wasTruncated);
            if (wasTruncated)
            {
                formatted += "\n...[document truncated for AI context]";
            }

            return new AiExtractedDocumentResult(
                FileName: safeName,
                ContentType: "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                Kind: "Docx",
                IsImage: false,
                RequiresMultimodalVision: false,
                ExtractedText: formatted,
                PreviewSnippet: BuildSnippet(formatted),
                RowOrPageCount: null);
        }

        // 4. PDF Document (.pdf — PdfPig text extraction + automatic Gemini Vision fallback for scanned PDFs)
        if (ext == ".pdf" || mime == "application/pdf")
        {
            var (pdfText, pageCount) = ExtractPdfText(fileBytes);
            var isScannedOrImagePdf = string.IsNullOrWhiteSpace(pdfText) || pdfText.Trim().Length < 30;
            var formatted = isScannedOrImagePdf
                ? null
                : TruncateText(pdfText, MaxPromptChars, out _);

            return new AiExtractedDocumentResult(
                FileName: safeName,
                ContentType: "application/pdf",
                Kind: "Pdf",
                IsImage: false,
                RequiresMultimodalVision: isScannedOrImagePdf,
                ExtractedText: formatted,
                PreviewSnippet: isScannedOrImagePdf
                    ? $"Scanned PDF ({pageCount} page(s)) — routed to Gemini Vision"
                    : BuildSnippet(formatted ?? ""),
                RowOrPageCount: pageCount);
        }

        return new AiExtractedDocumentResult(
            FileName: safeName,
            ContentType: string.IsNullOrWhiteSpace(mime) ? "application/octet-stream" : mime,
            Kind: "Unsupported",
            IsImage: false,
            RequiresMultimodalVision: false,
            ExtractedText: null,
            PreviewSnippet: $"Unsupported file format: {safeName}",
            RowOrPageCount: null);
    }

    private static string ExtractDocxText(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
            var entry = zip.GetEntry("word/document.xml");
            if (entry == null) return string.Empty;

            using var stream = entry.Open();
            var doc = XDocument.Load(stream);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var body = doc.Root?.Element(w + "body");
            if (body == null) return string.Empty;

            var sb = new StringBuilder();
            foreach (var child in body.Elements())
            {
                if (child.Name == w + "p")
                {
                    var pText = string.Concat(child.Descendants(w + "t").Select(t => t.Value)).Trim();
                    if (!string.IsNullOrWhiteSpace(pText))
                        sb.AppendLine(pText);
                }
                else if (child.Name == w + "tbl")
                {
                    foreach (var row in child.Elements(w + "tr"))
                    {
                        var cells = row.Elements(w + "tc")
                            .Select(tc => string.Concat(tc.Descendants(w + "t").Select(t => t.Value)).Trim())
                            .ToList();
                        if (cells.Any(c => !string.IsNullOrWhiteSpace(c)))
                            sb.AppendLine("| " + string.Join(" | ", cells) + " |");
                    }
                    sb.AppendLine();
                }
            }
            return sb.ToString().Trim();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static (string Text, int PageCount) ExtractPdfText(byte[] bytes)
    {
        try
        {
            using var pdf = PdfDocument.Open(bytes);
            var sb = new StringBuilder();
            var pageNum = 0;
            foreach (var page in pdf.GetPages())
            {
                pageNum++;
                var text = page.Text?.Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    sb.AppendLine($"--- Page {pageNum} ---");
                    sb.AppendLine(text);
                }
                if (sb.Length >= MaxPromptChars + 2000) break;
            }
            return (sb.ToString().Trim(), pdf.NumberOfPages);
        }
        catch
        {
            return (string.Empty, 0);
        }
    }

    private static string TruncateText(string text, int maxLen, out bool truncated)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLen)
        {
            truncated = false;
            return text ?? string.Empty;
        }
        truncated = true;
        return text[..maxLen];
    }

    private static string BuildSnippet(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var flat = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return flat.Length > 240 ? flat[..240] + "…" : flat;
    }
}
