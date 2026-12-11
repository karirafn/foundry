namespace Foundry.Shared.Infrastructure.Docker;

/// <summary>
/// An entry uploaded into a created container before it starts. <see cref="Path"/> is an absolute container path; the
/// entry takes its owner and mode from the tar header, so each declaration names the uid the image runs as.
/// </summary>
public abstract record ContainerFile
{
    private ContainerFile(string path, int uid, int gid, int mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!path.StartsWith('/') || path.Length < 2 || path.EndsWith('/'))
        {
            throw new ArgumentException($"A container file path must be absolute and not end in '/': '{path}'.", nameof(path));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(uid);
        ArgumentOutOfRangeException.ThrowIfNegative(gid);
        ArgumentOutOfRangeException.ThrowIfNegative(mode);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(mode, 0b111_111_111);

        Path = path;
        Uid = uid;
        Gid = gid;
        Mode = mode;
    }

    public string Path { get; }

    public int Uid { get; }

    public int Gid { get; }

    /// <summary>The permission bits, e.g. <c>0b110_100_100</c> for 0644.</summary>
    public int Mode { get; }

    /// <summary>A regular file whose <see cref="Content"/> is written as UTF-8 bytes.</summary>
    public sealed record Regular(string Path, string Content, int Uid, int Gid, int Mode)
        : ContainerFile(Path, Uid, Gid, Mode);

    /// <summary>A regular file written as its <see cref="Content"/> bytes, unchanged.</summary>
    public sealed record Bytes(string Path, ReadOnlyMemory<byte> Content, int Uid, int Gid, int Mode)
        : ContainerFile(Path, Uid, Gid, Mode);

    public sealed record Directory(string Path, int Uid, int Gid, int Mode) : ContainerFile(Path, Uid, Gid, Mode);
}
