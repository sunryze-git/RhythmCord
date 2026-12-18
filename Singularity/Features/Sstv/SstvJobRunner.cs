using Singularity.Features.Sstv.Dsp;
using Singularity.Infrastructure;
using Singularity.Observability;

namespace Singularity.Features.Sstv;

/// <summary>How a run answers the person who asked. Only <see cref="SendVideoAsync" /> is seen by the channel.</summary>
public interface ISstvReplies
{
    /// <summary>A private answer instead of starting, when nothing has been said yet.</summary>
    Task RefuseAsync(string message);

    /// <summary>The public "thinking" placeholder that the video later replaces.</summary>
    Task AcknowledgeAsync(CancellationToken cancellationToken);

    Task SendVideoAsync(string caption, byte[] video);

    /// <summary>A private failure message; the public placeholder is withdrawn.</summary>
    Task FailAsync(string message);
}

/// <summary>The image a run uses, as Discord describes the attachment.</summary>
public sealed record SstvImage(string Url, string? ContentType, long Size);

/// <summary>A problem with a run that is not the user's input, shown to them as is.</summary>
public sealed class SstvJobException(string message) : UserFacingException(message);

/// <summary>
///     One /sstv or "Send as SSTV" request from start to finish: checks, a job slot, the cooldown, then download and
///     transmission under one deadline. Failures stay private; only a finished video is posted.
/// </summary>
public sealed class SstvJobRunner(SstvService sstv, CommandCooldown cooldown, SstvOptions options, BotMetrics metrics, ErrorReporter errors)
{
    /// <summary>Discord's upload limit for bots in servers without boosts.</summary>
    internal long MaxUploadBytes { get; init; } = 10 * 1024 * 1024;

    public async Task RunAsync(ulong userId, SstvImage? image, SstvRequest request, ISstvReplies replies, CancellationToken stopping)
    {
        metrics.Command("sstv");

        if (image is null)
        {
            await replies.RefuseAsync("That message has no image attached.");
            return;
        }

        try
        {
            sstv.CheckAttachment(image.ContentType, image.Size);
        }
        catch (SstvInputException ex)
        {
            await replies.RefuseAsync(ex.Message);
            return;
        }

        // Take the slot before the cooldown, so nobody is charged a cooldown for a run that never started.
        using var slot = sstv.TryReserve();
        if (slot is null)
        {
            await replies.RefuseAsync("I'm already transmitting as much as I can. Try again in a moment.");
            return;
        }

        if (!cooldown.TryAcquire("sstv", userId, options.Cooldown, out var remaining))
        {
            slot.Dispose();
            metrics.CooldownHit();
            await replies.RefuseAsync($"Slow down! Try again in {Math.Ceiling(remaining.TotalSeconds)}s.");
            return;
        }

        byte[]? video = null;
        string? failure = null;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stopping))
        {
            // The deadline starts before the acknowledgement, so a stuck Discord request can't keep the slot either.
            deadline.CancelAfter(options.JobTimeout);
            try
            {
                await replies.AcknowledgeAsync(deadline.Token);
            }
            catch (Exception ex)
            {
                // Without an acknowledgement the interaction is gone; there is nobody left to answer.
                errors.Record(ex, "sstv.respond", "Could not acknowledge the SSTV command.");
                return;
            }

            try
            {
                var bytes = await sstv.DownloadAsync(image.Url, deadline.Token);
                video = await sstv.TransmitAsync(bytes, request, deadline.Token);
                if (video.Length > MaxUploadBytes)
                    throw new SstvJobException("The video came out too big for Discord. Try Robot36.");
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                video = null;
                failure = "I'm restarting, so that transmission was cut off. Try again in a minute.";
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                video = null;
                failure = errors.Report(new SstvJobException("That transmission took too long. Try again, or use Robot36."), "sstv");
            }
            catch (Exception ex)
            {
                video = null;
                failure = errors.Report(ex, "sstv");
            }
        }

        slot.Dispose(); // free it before waiting on Discord

        if (video is not null)
        {
            try
            {
                await replies.SendVideoAsync($"{SstvMode.Get(request.Mode).Name} over {Describe(request.Signal)}", video);
                return;
            }
            catch (Exception ex)
            {
                errors.Record(ex, "sstv.respond", "Could not upload the SSTV video to Discord.");
                failure = "Discord wouldn't take the video. Try again in a moment.";
            }
        }

        try
        {
            await replies.FailAsync(failure!);
        }
        catch (Exception ex)
        {
            errors.Record(ex, "sstv.respond", "Could not tell the user why the SSTV command failed.");
        }
    }

    private static string Describe(SstvSignal signal) => signal switch
    {
        SstvSignal.Phone => "a phone recording",
        SstvSignal.Clean => "a clean channel",
        _ => "shortwave radio"
    };
}
