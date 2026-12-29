using System.Security.Cryptography;

using Docker.DotNet;
using Docker.DotNet.Models;

namespace Foundry.IntegrationTests.Shared.Infrastructure.Docker;

internal sealed record TestImage(string Name, string Tag)
{
    public static readonly TestImage Alpine = new("alpine", "3.24");
    public static readonly TestImage Busybox = new("busybox", "1.37");

    internal string MirrorReference => $"public.ecr.aws/docker/library/{Name}:{Tag}";

    internal string HubReference => $"{Name}:{Tag}";
}

/// <summary>
/// Makes a test image available through one path. The mirror comes first because Docker Hub refuses anonymous pulls
/// from some runner addresses for the length of a job.
/// </summary>
internal static class TestImages
{
    private const int Rounds = 3;

    public static Task<string> EnsureAsync(IImageOperations images, TestImage image, CancellationToken ct)
        => EnsureAsync(images, image, Delay, ct);

    internal static async Task<string> EnsureAsync(
        IImageOperations images,
        TestImage image,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken ct)
    {
        string[] references = [image.MirrorReference, image.HubReference];

        foreach (string reference in references)
        {
            if (await IsPresentAsync(images, reference, ct))
            {
                return reference;
            }
        }

        Exception? last = null;
        for (int round = 1; round <= Rounds; round++)
        {
            foreach (string reference in references)
            {
                try
                {
                    await PullAsync(images, reference, ct);
                    return reference;
                }
                catch (Exception ex) when (IsPullFailure(ex, ct))
                {
                    last = ex;
                }
            }

            if (round < Rounds)
            {
                TimeSpan wait = TimeSpan.FromSeconds(Math.Pow(2, round))
                    + TimeSpan.FromMilliseconds(RandomNumberGenerator.GetInt32(0, 501));
                await delay(wait, ct);
            }
        }

        throw new InvalidOperationException(
            $"Could not pull {image.MirrorReference} or {image.HubReference} after {Rounds} rounds.",
            last);
    }

    private static Task Delay(TimeSpan wait, CancellationToken ct) => Task.Delay(wait, ct);

    private static async Task<bool> IsPresentAsync(IImageOperations images, string reference, CancellationToken ct)
    {
        try
        {
            await images.InspectImageAsync(reference, ct);
            return true;
        }
        catch (DockerImageNotFoundException)
        {
            return false;
        }
    }

    private static async Task PullAsync(IImageOperations images, string reference, CancellationToken ct)
    {
        (string repository, string tag) = Split(reference);
        ErrorCapture capture = new();
        await images.CreateImageAsync(
            new ImagesCreateParameters { FromImage = repository, Tag = tag },
            authConfig: null,
            progress: capture,
            cancellationToken: ct);
        if (capture.Error is not null)
        {
            throw new IOException($"Pulling {reference} failed: {capture.Error}");
        }
    }

    private static (string Repository, string Tag) Split(string reference)
    {
        int colon = reference.LastIndexOf(':');
        return (reference[..colon], reference[(colon + 1)..]);
    }

    private static bool IsPullFailure(Exception ex, CancellationToken ct)
        => ex switch
        {
            OperationCanceledException => !ct.IsCancellationRequested,
            DockerApiException or HttpRequestException or IOException or TimeoutException => true,
            _ => false,
        };

    // Synchronous, unlike Progress<T>, so an error is recorded before the pull call returns.
    private sealed class ErrorCapture : IProgress<JSONMessage>
    {
        public string? Error { get; private set; }

        public void Report(JSONMessage value)
        {
            if (value.Error is not null)
            {
                Error ??= value.Error.Message ?? "unknown error";
            }
        }
    }
}
