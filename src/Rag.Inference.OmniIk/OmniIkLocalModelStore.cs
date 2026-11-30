using System.Buffers.Binary;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Rag.Inference.OmniIk;

/// <summary>
/// Imports verified, local GGUF files into an explicitly configured managed root.
/// This store does not select a model or update active inference configuration.
/// </summary>
public sealed class OmniIkLocalModelStore
{
    private const int BufferSize = 128 * 1024;
    private const int MinimumGgufHeaderLength = 24;
    private const string ModelDirectoryName = "sha256";
    private const string ModelFileName = "model.gguf";
    private const string LockFileName = ".model.gguf.import.lock";
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(40);
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint CreateNew = 1;
    private const uint OpenExisting = 3;
    private const uint OpenAlways = 4;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint FileFlagSequentialScan = 0x08000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;

    private readonly string _managedRoot;
    private readonly string _managedRootPrefix;

    public OmniIkLocalModelStore(string managedRootDirectory)
    {
        _managedRoot = NormalizeLocalPath(managedRootDirectory, nameof(managedRootDirectory));
        if (string.Equals(_managedRoot, Path.GetPathRoot(_managedRoot), StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The managed root must be a directory below a local drive root.", nameof(managedRootDirectory));
        }

        _managedRootPrefix = _managedRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
    }

    public string ManagedRootDirectory => _managedRoot;

    /// <summary>
    /// Validates the source, its declared identity, the destination route, and available space without creating files or directories.
    /// The result is a point-in-time check; ImportAsync repeats the checks while holding the destination lock.
    /// </summary>
    public async Task<OmniIkModelStorePreflightResult> PreflightAsync(
        OmniIkModelStoreImportRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validated = ValidateRequest(request);
        var destinationPath = GetDestinationPath(validated.Sha256);
        EnsureDestinationIsUnderManagedRoot(destinationPath);
        EnsureNoReparsePoints(destinationPath, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination");

        await using var source = OpenSource(validated.SourcePath);
        await ValidateSourceSizeAndHeaderAsync(source, validated.SizeBytes, cancellationToken).ConfigureAwait(false);
        var sourceHash = await ComputeSha256Async(source, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(sourceHash, validated.Sha256, StringComparison.Ordinal))
        {
            throw Error(OmniIkModelStoreErrorCode.SourceHashMismatch, "The source SHA-256 does not match the declared identity.");
        }

        var destinationState = await GetDestinationStateAsync(
            destinationPath,
            validated.SizeBytes,
            validated.Sha256,
            cancellationToken).ConfigureAwait(false);

        var availableBytes = GetAvailableBytes();
        if (destinationState == OmniIkModelStoreDestinationState.CopyRequired && availableBytes < validated.SizeBytes)
        {
            throw Error(OmniIkModelStoreErrorCode.InsufficientSpace, "The managed volume does not have enough free space for the verified model file.");
        }

        return new OmniIkModelStorePreflightResult(
            validated.SourcePath,
            destinationPath,
            validated.SizeBytes,
            validated.Sha256,
            validated.Identity,
            destinationState,
            availableBytes);
    }

    /// <summary>
    /// Copies a verified local GGUF into the hash-derived destination. Existing identical files are reused;
    /// a different file at that destination is never overwritten.
    /// </summary>
    public async Task<OmniIkModelStoreReceipt> ImportAsync(
        OmniIkModelStoreImportRequest request,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validated = ValidateRequest(request);
        var destinationPath = GetDestinationPath(validated.Sha256);
        var destinationDirectory = Path.GetDirectoryName(destinationPath)!;
        EnsureDestinationIsUnderManagedRoot(destinationPath);

        await using var source = OpenSource(validated.SourcePath);
        await ValidateSourceSizeAndHeaderAsync(source, validated.SizeBytes, cancellationToken).ConfigureAwait(false);

        EnsureManagedDirectoryExists(destinationDirectory, cancellationToken);
        EnsureNoReparsePoints(destinationDirectory, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination directory");

        var lockPath = Path.Combine(destinationDirectory, LockFileName);
        await using var destinationLock = await AcquireDestinationLockAsync(lockPath, cancellationToken).ConfigureAwait(false);

        EnsureNoReparsePoints(destinationDirectory, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination directory");
        var existingState = await GetDestinationStateAsync(
            destinationPath,
            validated.SizeBytes,
            validated.Sha256,
            cancellationToken).ConfigureAwait(false);

        if (existingState == OmniIkModelStoreDestinationState.AlreadyPresent)
        {
            var sourceHash = await ComputeSha256Async(source, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(sourceHash, validated.Sha256, StringComparison.Ordinal))
            {
                throw Error(OmniIkModelStoreErrorCode.SourceHashMismatch, "The source SHA-256 does not match the declared identity.");
            }

            return CreateReceipt(validated, destinationPath, OmniIkModelStoreImportDisposition.ReusedExisting);
        }

        var availableBytes = GetAvailableBytes();
        if (availableBytes < validated.SizeBytes)
        {
            throw Error(OmniIkModelStoreErrorCode.InsufficientSpace, "The managed volume does not have enough free space for the verified model file.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        EnsureNoReparsePoints(destinationDirectory, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination directory");

        var temporaryPath = Path.Combine(destinationDirectory, $".{ModelFileName}.{Guid.NewGuid():N}.tmp");
        var ownsTemporary = false;
        try
        {
            string copiedHash;
            long copiedBytes;
            var fileOptions = FileOptions.Asynchronous | FileOptions.SequentialScan;
            await using (var temporary = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                fileOptions))
            {
                ownsTemporary = true;
                (copiedHash, copiedBytes) = await CopyAndHashAsync(source, temporary, cancellationToken).ConfigureAwait(false);
                await temporary.FlushAsync(cancellationToken).ConfigureAwait(false);
                temporary.Flush(flushToDisk: true);
            }

            if (copiedBytes != validated.SizeBytes)
            {
                throw Error(OmniIkModelStoreErrorCode.SourceSizeMismatch, "The copied byte count does not match the declared size.");
            }

            if (!string.Equals(copiedHash, validated.Sha256, StringComparison.Ordinal))
            {
                throw Error(OmniIkModelStoreErrorCode.SourceHashMismatch, "The copied bytes do not match the declared SHA-256.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            await using (var verification = OpenRegularFileForRead(temporaryPath, OmniIkModelStoreErrorCode.UnsafeManagedPath, "temporary model"))
            {
                await ValidateFileAsync(
                    verification,
                    validated.SizeBytes,
                    validated.Sha256,
                    OmniIkModelStoreErrorCode.SourceSizeMismatch,
                    OmniIkModelStoreErrorCode.SourceHashMismatch,
                    cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            EnsureNoReparsePoints(destinationDirectory, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination directory");
            if (!string.Equals(Path.GetPathRoot(temporaryPath), Path.GetPathRoot(destinationPath), StringComparison.OrdinalIgnoreCase))
            {
                throw Error(OmniIkModelStoreErrorCode.UnsafeManagedPath, "The temporary file and destination must be on the same volume.");
            }

            try
            {
                File.Move(temporaryPath, destinationPath, overwrite: false);
                ownsTemporary = false;
            }
            catch (IOException) when (PathExists(destinationPath))
            {
                var racedState = await GetDestinationStateAsync(
                    destinationPath,
                    validated.SizeBytes,
                    validated.Sha256,
                    cancellationToken).ConfigureAwait(false);
                if (racedState != OmniIkModelStoreDestinationState.AlreadyPresent)
                {
                    throw Error(OmniIkModelStoreErrorCode.DestinationConflict, "A different file appeared at the managed destination; it was not overwritten.");
                }

                return CreateReceipt(validated, destinationPath, OmniIkModelStoreImportDisposition.ReusedExisting);
            }

            EnsureNoReparsePoints(destinationPath, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination");
            return CreateReceipt(validated, destinationPath, OmniIkModelStoreImportDisposition.Imported);
        }
        finally
        {
            if (ownsTemporary)
            {
                DeleteOwnedTemporaryFile(temporaryPath);
            }
        }
    }

    private static ValidatedRequest ValidateRequest(OmniIkModelStoreImportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ExpectedSizeBytes < MinimumGgufHeaderLength)
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidRequest, "The expected size must be large enough to contain a GGUF header.");
        }

        if (request.ExpectedSha256 is null || request.ExpectedSha256.Length != 64 || !request.ExpectedSha256.All(Uri.IsHexDigit))
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidRequest, "ExpectedSha256 must contain exactly 64 hexadecimal characters.");
        }

        if (request.Identity is null || string.IsNullOrWhiteSpace(request.Identity.ModelId))
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidRequest, "A non-empty caller-provided model identity is required.");
        }

        if (request.Identity.Revision is not null && string.IsNullOrWhiteSpace(request.Identity.Revision)
            || request.Identity.Precision is not null && string.IsNullOrWhiteSpace(request.Identity.Precision))
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidRequest, "Optional identity fields must be null or non-empty.");
        }

        if (string.IsNullOrWhiteSpace(request.SourcePath) || !Path.IsPathFullyQualified(request.SourcePath))
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidRequest, "SourcePath must be an absolute local file path.");
        }

        string sourcePath;
        try
        {
            sourcePath = NormalizeLocalPath(request.SourcePath, nameof(request.SourcePath));
        }
        catch (ArgumentException ex)
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidRequest, ex.Message, ex);
        }

        var provenance = CopyProvenance(request.Provenance);
        return new ValidatedRequest(
            sourcePath,
            request.ExpectedSizeBytes,
            request.ExpectedSha256.ToLowerInvariant(),
            request.Identity,
            provenance);
    }

    private string GetDestinationPath(string sha256) => Path.Combine(_managedRoot, ModelDirectoryName, sha256, ModelFileName);

    private void EnsureDestinationIsUnderManagedRoot(string destinationPath)
    {
        var fullPath = Path.GetFullPath(destinationPath);
        if (!fullPath.StartsWith(_managedRootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw Error(OmniIkModelStoreErrorCode.UnsafeManagedPath, "The computed destination escapes the configured managed root.");
        }
    }

    private static async Task<FileStream> AcquireDestinationLockAsync(string lockPath, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureNoReparsePoints(lockPath, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination lock");
            try
            {
                var file = OpenFileNoFollow(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, asynchronous: true);
                try
                {
                    var attributes = GetHandleAttributes(file);
                    if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
                    {
                        throw Error(OmniIkModelStoreErrorCode.UnsafeManagedPath, "The destination lock path is not a regular file.");
                    }

                    return file;
                }
                catch
                {
                    await file.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }
            catch (IOException ex) when (IsSharingViolation(ex))
            {
                await Task.Delay(LockRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsSharingViolation(IOException exception)
    {
        var nativeError = exception.HResult & 0xFFFF;
        return nativeError is 32 or 33
            || exception.InnerException is Win32Exception win32 && win32.NativeErrorCode is 32 or 33;
    }

    private static FileStream OpenSource(string path)
    {
        EnsureNoReparsePoints(path, OmniIkModelStoreErrorCode.SourceIsReparsePoint, "source");
        FileStream stream;
        try
        {
            stream = OpenFileNoFollow(path, FileMode.Open, FileAccess.Read, FileShare.Read, asynchronous: true);
        }
        catch (FileNotFoundException ex)
        {
            throw Error(OmniIkModelStoreErrorCode.SourceNotFound, "The source file does not exist.", ex);
        }
        catch (DirectoryNotFoundException ex)
        {
            throw Error(OmniIkModelStoreErrorCode.SourceNotFound, "The source file does not exist.", ex);
        }

        try
        {
            var attributes = GetHandleAttributes(stream);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw Error(OmniIkModelStoreErrorCode.SourceIsReparsePoint, "The source file is a reparse point and will not be followed.");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                throw Error(OmniIkModelStoreErrorCode.SourceNotRegularFile, "The source path is a directory, not a regular file.");
            }

            EnsureNoReparsePoints(path, OmniIkModelStoreErrorCode.SourceIsReparsePoint, "source");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static FileStream OpenRegularFileForRead(string path, OmniIkModelStoreErrorCode reparseErrorCode, string label)
    {
        EnsureNoReparsePoints(path, reparseErrorCode, label);
        var stream = OpenFileNoFollow(path, FileMode.Open, FileAccess.Read, FileShare.Read, asynchronous: true);
        try
        {
            var attributes = GetHandleAttributes(stream);
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
            {
                throw Error(reparseErrorCode, $"The {label} path is not a regular file.");
            }

            EnsureNoReparsePoints(path, reparseErrorCode, label);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static async Task ValidateSourceSizeAndHeaderAsync(
        FileStream source,
        long expectedSize,
        CancellationToken cancellationToken)
    {
        if (source.Length != expectedSize)
        {
            throw Error(OmniIkModelStoreErrorCode.SourceSizeMismatch, "The source file size does not match the declared size.");
        }

        await ValidateGgufHeaderAsync(source, cancellationToken).ConfigureAwait(false);
    }

    private static async Task ValidateFileAsync(
        FileStream file,
        long expectedSize,
        string expectedSha256,
        OmniIkModelStoreErrorCode sizeMismatchCode,
        OmniIkModelStoreErrorCode hashMismatchCode,
        CancellationToken cancellationToken)
    {
        if (file.Length != expectedSize)
        {
            throw Error(sizeMismatchCode, "The file size does not match the declared size.");
        }

        await ValidateGgufHeaderAsync(file, cancellationToken).ConfigureAwait(false);
        var actualHash = await ComputeSha256Async(file, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(actualHash, expectedSha256, StringComparison.Ordinal))
        {
            throw Error(hashMismatchCode, "The file SHA-256 does not match the declared identity.");
        }
    }

    private static async Task ValidateGgufHeaderAsync(FileStream stream, CancellationToken cancellationToken)
    {
        if (stream.Length < MinimumGgufHeaderLength)
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidGgufHeader, "The file is too short to contain a GGUF header.");
        }

        var header = new byte[MinimumGgufHeaderLength];
        stream.Position = 0;
        try
        {
            await stream.ReadExactlyAsync(header.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException ex)
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidGgufHeader, "The GGUF header is truncated.", ex);
        }

        if (header[0] != (byte)'G' || header[1] != (byte)'G' || header[2] != (byte)'U' || header[3] != (byte)'F')
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidGgufHeader, "The file does not start with the GGUF magic bytes.");
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4, 4));
        var tensorCount = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8, 8));
        var metadataCount = BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(16, 8));
        if (version is < 2 or > 3 || tensorCount == 0 || metadataCount == 0 || tensorCount > 1_000_000 || metadataCount > 1_000_000)
        {
            throw Error(OmniIkModelStoreErrorCode.InvalidGgufHeader, "The minimal GGUF header fields are invalid or unsupported.");
        }

        stream.Position = 0;
    }

    private static async Task<string> ComputeSha256Async(FileStream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            hash.AppendData(buffer, 0, read);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static async Task<(string Sha256, long BytesCopied)> CopyAndHashAsync(
        FileStream source,
        FileStream destination,
        CancellationToken cancellationToken)
    {
        source.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long bytesCopied = 0;
        int read;
        while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer, 0, read);
            bytesCopied = checked(bytesCopied + read);
        }

        return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), bytesCopied);
    }

    private async Task<OmniIkModelStoreDestinationState> GetDestinationStateAsync(
        string destinationPath,
        long expectedSize,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        EnsureDestinationIsUnderManagedRoot(destinationPath);
        EnsureNoReparsePoints(destinationPath, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination");

        if (!TryGetAttributes(destinationPath, out var attributes))
        {
            return OmniIkModelStoreDestinationState.CopyRequired;
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
        {
            throw Error(OmniIkModelStoreErrorCode.UnsafeManagedPath, "The managed destination is not a regular file.");
        }

        try
        {
            await using var existing = OpenRegularFileForRead(
                destinationPath,
                OmniIkModelStoreErrorCode.UnsafeManagedPath,
                "managed destination");
            await ValidateFileAsync(
                existing,
                expectedSize,
                expectedSha256,
                OmniIkModelStoreErrorCode.DestinationConflict,
                OmniIkModelStoreErrorCode.DestinationConflict,
                cancellationToken).ConfigureAwait(false);
            return OmniIkModelStoreDestinationState.AlreadyPresent;
        }
        catch (OmniIkModelStoreException ex) when (ex.Code is OmniIkModelStoreErrorCode.DestinationConflict or OmniIkModelStoreErrorCode.InvalidGgufHeader)
        {
            throw Error(OmniIkModelStoreErrorCode.DestinationConflict, "A different file already exists at the managed destination; it was not overwritten.", ex);
        }
    }

    private void EnsureManagedDirectoryExists(string targetDirectory, CancellationToken cancellationToken)
    {
        EnsureDestinationIsUnderManagedRoot(targetDirectory + Path.DirectorySeparatorChar + "placeholder");
        var fullPath = Path.GetFullPath(targetDirectory);
        EnsureNoReparsePoints(fullPath, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination directory");

        var volumeRoot = Path.GetPathRoot(fullPath)!;
        var current = volumeRoot;
        var segments = fullPath[volumeRoot.Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            current = Path.Combine(current, segment);
            if (!TryGetAttributes(current, out var attributes))
            {
                Directory.CreateDirectory(current);
                attributes = File.GetAttributes(current);
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
            {
                throw Error(OmniIkModelStoreErrorCode.UnsafeManagedPath, "A managed destination directory component is not a regular directory.");
            }
        }

        EnsureNoReparsePoints(fullPath, OmniIkModelStoreErrorCode.UnsafeManagedPath, "destination directory");
    }

    private static void EnsureNoReparsePoints(string path, OmniIkModelStoreErrorCode errorCode, string label)
    {
        var fullPath = Path.GetFullPath(path);
        var volumeRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(volumeRoot))
        {
            throw Error(errorCode, $"The {label} path has no local volume root.");
        }

        var current = volumeRoot;
        var segments = fullPath[volumeRoot.Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            if (!TryGetAttributes(current, out var attributes))
            {
                return;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw Error(errorCode, $"The {label} path contains a reparse point; it will not be followed.");
            }
        }
    }

    private static bool TryGetAttributes(string path, out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            attributes = default;
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            attributes = default;
            return false;
        }
    }

    private static FileStream OpenFileNoFollow(
        string path,
        FileMode mode,
        FileAccess access,
        FileShare share,
        bool asynchronous)
    {
        if (!OperatingSystem.IsWindows())
        {
            var options = asynchronous ? FileOptions.Asynchronous | FileOptions.SequentialScan : FileOptions.SequentialScan;
            return new FileStream(path, mode, access, share, BufferSize, options);
        }

        var desiredAccess = 0u;
        if ((access & FileAccess.Read) != 0)
        {
            desiredAccess |= GenericRead;
        }

        if ((access & FileAccess.Write) != 0)
        {
            desiredAccess |= GenericWrite;
        }

        var shareMode = 0u;
        if ((share & FileShare.Read) != 0)
        {
            shareMode |= FileShareRead;
        }

        if ((share & FileShare.Write) != 0)
        {
            shareMode |= FileShareWrite;
        }

        if ((share & FileShare.Delete) != 0)
        {
            shareMode |= FileShareDelete;
        }

        var creationDisposition = mode switch
        {
            FileMode.CreateNew => CreateNew,
            FileMode.Open => OpenExisting,
            FileMode.OpenOrCreate => OpenAlways,
            _ => throw new ArgumentOutOfRangeException(nameof(mode), "Unsupported file mode for no-follow open.")
        };
        var flags = FileAttributeNormal | FileFlagOpenReparsePoint | FileFlagSequentialScan;
        if (asynchronous)
        {
            flags |= FileFlagOverlapped;
        }

        var nativePath = path.Length >= 240 ? "\\\\?\\" + Path.GetFullPath(path) : path;
        var handle = CreateFileW(
            nativePath,
            desiredAccess,
            shareMode,
            IntPtr.Zero,
            creationDisposition,
            flags,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var errorCode = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw CreateNativeFileOpenException(path, errorCode);
        }

        try
        {
            return new FileStream(handle, access, BufferSize, asynchronous);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static FileAttributes GetHandleAttributes(FileStream stream)
    {
        if (!OperatingSystem.IsWindows())
        {
            return File.GetAttributes(stream.Name);
        }

        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var information))
        {
            throw new IOException("Could not inspect the opened file handle.", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        return (FileAttributes)information.FileAttributes;
    }

    private static Exception CreateNativeFileOpenException(string path, int errorCode)
    {
        var innerException = new Win32Exception(errorCode);
        return errorCode switch
        {
            2 => new FileNotFoundException("The requested file does not exist.", path, innerException),
            3 => new DirectoryNotFoundException("A directory in the requested path does not exist.", innerException),
            5 => new UnauthorizedAccessException("Access to the requested path was denied.", innerException),
            _ => new IOException("The requested file could not be opened.", innerException)
        };
    }

    private long GetAvailableBytes()
    {
        var volume = Path.GetPathRoot(_managedRoot)!;
        var drive = new DriveInfo(volume);
        if (!drive.IsReady)
        {
            throw Error(OmniIkModelStoreErrorCode.ManagedVolumeUnavailable, "The configured managed volume is not ready.");
        }

        return drive.AvailableFreeSpace;
    }

    private static bool PathExists(string path) => TryGetAttributes(path, out _);

    private static void DeleteOwnedTemporaryFile(string path)
    {
        if (!TryGetAttributes(path, out var attributes))
        {
            return;
        }

        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) != 0)
        {
            throw Error(OmniIkModelStoreErrorCode.UnsafeManagedPath, "The owned temporary path changed into a non-regular file; it was not deleted.");
        }

        File.Delete(path);
    }

    private static string NormalizeLocalPath(string path, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || path.StartsWith("\\\\", StringComparison.Ordinal)
            || path.StartsWith("\\?\\", StringComparison.Ordinal)
            || path.StartsWith("\\.\\", StringComparison.Ordinal))
        {
            throw new ArgumentException("A fully qualified local drive path is required.", parameterName);
        }

        var fullPath = Path.GetFullPath(path);
        var volumeRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(volumeRoot)
            || volumeRoot.Length != 3
            || !char.IsAsciiLetter(volumeRoot[0])
            || volumeRoot[1] != ':'
            || volumeRoot[2] != Path.DirectorySeparatorChar)
        {
            throw new ArgumentException("Only local drive-letter paths are supported; network and device paths are rejected.", parameterName);
        }

        return fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static IReadOnlyDictionary<string, string>? CopyProvenance(IReadOnlyDictionary<string, string>? provenance)
    {
        if (provenance is null)
        {
            return null;
        }

        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in provenance)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
            {
                throw Error(OmniIkModelStoreErrorCode.InvalidRequest, "Provenance keys must be non-empty and values must be supplied by the caller.");
            }

            copy.Add(pair.Key, pair.Value);
        }

        return new ReadOnlyDictionary<string, string>(copy);
    }

    private static OmniIkModelStoreReceipt CreateReceipt(
        ValidatedRequest request,
        string destinationPath,
        OmniIkModelStoreImportDisposition disposition) => new(
            request.SourcePath,
            destinationPath,
            request.SizeBytes,
            request.Sha256,
            request.Identity,
            "GGUF",
            disposition,
            request.Provenance);

    private static OmniIkModelStoreException Error(
        OmniIkModelStoreErrorCode code,
        string message,
        Exception? innerException = null) => new(code, message, innerException);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle fileHandle, out ByHandleFileInformation information);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    private sealed record ValidatedRequest(
        string SourcePath,
        long SizeBytes,
        string Sha256,
        OmniIkModelStoreIdentity Identity,
        IReadOnlyDictionary<string, string>? Provenance);
}

public sealed record OmniIkModelStoreIdentity(
    string ModelId,
    string? Revision = null,
    string? Precision = null);

public sealed record OmniIkModelStoreImportRequest(
    string SourcePath,
    long ExpectedSizeBytes,
    string ExpectedSha256,
    OmniIkModelStoreIdentity Identity,
    IReadOnlyDictionary<string, string>? Provenance = null);

public enum OmniIkModelStoreDestinationState
{
    CopyRequired,
    AlreadyPresent
}

public enum OmniIkModelStoreImportDisposition
{
    Imported,
    ReusedExisting
}

public sealed record OmniIkModelStorePreflightResult(
    string SourcePath,
    string DestinationPath,
    long SizeBytes,
    string Sha256,
    OmniIkModelStoreIdentity Identity,
    OmniIkModelStoreDestinationState DestinationState,
    long AvailableSpaceBytes);

public sealed record OmniIkModelStoreReceipt(
    string SourcePath,
    string DestinationPath,
    long SizeBytes,
    string Sha256,
    OmniIkModelStoreIdentity Identity,
    string Format,
    OmniIkModelStoreImportDisposition Disposition,
    IReadOnlyDictionary<string, string>? Provenance);

public enum OmniIkModelStoreErrorCode
{
    InvalidRequest,
    SourceNotFound,
    SourceNotRegularFile,
    SourceIsReparsePoint,
    SourceSizeMismatch,
    SourceHashMismatch,
    InvalidGgufHeader,
    UnsafeManagedPath,
    InsufficientSpace,
    DestinationConflict,
    ManagedVolumeUnavailable
}

public sealed class OmniIkModelStoreException : IOException
{
    public OmniIkModelStoreException(OmniIkModelStoreErrorCode code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    public OmniIkModelStoreErrorCode Code { get; }
}
