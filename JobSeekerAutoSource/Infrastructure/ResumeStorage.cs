using System.IO.Compression;
using System.Text.RegularExpressions;
using JobSeekerAutoSource.Application;

namespace JobSeekerAutoSource.Infrastructure;

// Files stay outside the static web root; only the authenticated endpoint can return them.
public sealed class ResumeStorage(IWebHostEnvironment environment) : IResumeStorage
{
    public const int MaxBytes = 5 * 1024 * 1024; // Limit uploads to five MiB.
    private readonly string folder = Path.Combine(environment.ContentRootPath, "App_Data", "resumes"); // Private storage directory.

    public async Task<string> SaveAsync(Stream stream, string originalName, CancellationToken cancellationToken) // Validate content and size before persisting a private upload.
    {
        var extension = Path.GetExtension(originalName).ToLowerInvariant(); // Never use the original name as a path.
        if (extension is not (".pdf" or ".docx")) throw new ArgumentException("Choose a PDF or DOCX file."); // Allow only the two résumé document formats.
        using var buffer = new MemoryStream(); // A bounded buffer lets us inspect content before writing.
        var block = new byte[8192]; // Read small chunks to enforce the limit even for unknown-length streams.
        int read; // Track the number of bytes read in each chunk.
        while ((read = await stream.ReadAsync(block, cancellationToken)) > 0) // Read until the stream ends without allocating based on untrusted file size.
        {
            if (buffer.Length + read > MaxBytes) throw new ArgumentException("The résumé must be 5 MB or smaller."); // Fail as soon as a file exceeds the configured cap.
            await buffer.WriteAsync(block.AsMemory(0, read), cancellationToken); // Append validated-size data.
        }
        if (extension == ".pdf" && !buffer.ToArray().AsSpan().StartsWith("%PDF-"u8)) throw new ArgumentException("The file is not a PDF."); // Check the content signature, not just the extension.
        if (extension == ".docx") // DOCX is an Open XML ZIP, not merely any renamed file.
        {
            try
            {
                buffer.Position = 0; // Read the ZIP directory from the beginning.
                using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true); // No extraction, so no zip-slip risk.
                if (archive.GetEntry("[Content_Types].xml") is null || archive.GetEntry("word/document.xml") is null) // Require the basic entries of a Word Open XML document.
                    throw new ArgumentException("The file is not a DOCX document."); // A renamed ZIP is not a valid résumé document.
            }
            catch (InvalidDataException) { throw new ArgumentException("The file is not a valid DOCX document."); } // Report a corrupt ZIP as an invalid DOCX file.
        }
        Directory.CreateDirectory(folder); // Create private storage on first upload.
        var name = Guid.NewGuid().ToString("N") + extension; // Unpredictable safe storage name.
        var path = Path.Combine(folder, name); // Only a generated name is used.
        try { await File.WriteAllBytesAsync(path, buffer.ToArray(), cancellationToken); } // Save the validated upload.
        catch { File.Delete(path); throw; } // Clean up incomplete writes.
        return name; // Return only the generated name for database storage.
    }

    public string? Resolve(string? generatedName) // Resolve only a valid generated filename in the private folder.
    {
        if (generatedName is null || !Regex.IsMatch(generatedName, @"\A[a-f0-9]{32}\.(pdf|docx)\z")) return null; // Reject traversal and arbitrary filenames.
        var path = Path.Combine(folder, generatedName); // Resolve inside private storage only.
        return File.Exists(path) ? path : null; // A missing file blocks submissions.
    }

    public void Delete(string? generatedName) // Remove a private file when a failed upload must be cleaned up.
    {
        var path = Resolve(generatedName); // Apply the same safe-name policy.
        if (path is not null) File.Delete(path); // Remove only a generated private file.
    }
}
