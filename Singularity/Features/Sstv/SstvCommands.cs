using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetCord;
using NetCord.Rest;
using NetCord.Services.ApplicationCommands;
using Singularity.Features.Sstv.Dsp;

namespace Singularity.Features.Sstv;

public enum SstvModeChoice
{
    [SlashCommandChoice(Name = "Robot36 (37 s)")]
    Robot36,
    [SlashCommandChoice(Name = "Martin M1 (2 min)")]
    Martin1
}

public enum SstvSignalChoice
{
    [SlashCommandChoice(Name = "Shortwave radio")]
    Radio,
    [SlashCommandChoice(Name = "Phone recording a speaker")]
    Phone,
    [SlashCommandChoice(Name = "Clean hiss")]
    Clean
}

public enum SstvNoiseChoice
{
    [SlashCommandChoice(Name = "Light")]
    Light,
    [SlashCommandChoice(Name = "Normal")]
    Normal,
    [SlashCommandChoice(Name = "Heavy")]
    Heavy
}

public class SstvCommands(SstvJobRunner runner, IHostApplicationLifetime lifetime, ILogger<SstvCommands> logger)
    : ApplicationCommandModule<ApplicationCommandContext>
{
    internal const string MessageCommandName = "Send as SSTV";

    [SlashCommand("sstv", "Send an image over a simulated SSTV radio link and get the video back.")]
    public Task SendAsync(
        [SlashCommandParameter(Name = "image", Description = "The picture to transmit")]
        Attachment image,

        [SlashCommandParameter(Name = "mode", Description = "SSTV mode (default Robot36)")]
        SstvModeChoice mode = SstvModeChoice.Robot36,

        [SlashCommandParameter(Name = "signal", Description = "What the signal goes through (default shortwave radio)")]
        SstvSignalChoice signal = SstvSignalChoice.Radio,

        [SlashCommandParameter(Name = "noise", Description = "How rough the reception is (default normal)")]
        SstvNoiseChoice noise = SstvNoiseChoice.Normal) =>
        RunAsync(image, new SstvRequest((SstvModeKind)mode, (SstvSignal)signal, (SstvNoise)noise));

    [MessageCommand(MessageCommandName)]
    public Task SendMessageAsync()
    {
        var target = (Context.Interaction as MessageCommandInteraction)?.Data.TargetMessage;
        var image = target?.Attachments.FirstOrDefault(a => a.ContentType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true);
        return RunAsync(image, new SstvRequest(SstvModeKind.Robot36, SstvSignal.Radio, SstvNoise.Normal));
    }

    private async Task RunAsync(Attachment? attachment, SstvRequest request)
    {
        using var scope = logger.BeginScope("guild={GuildId} user={UserId}", Context.Guild?.Id, Context.User.Id);
        var image = attachment is null ? null : new SstvImage(attachment.Url, attachment.ContentType, attachment.Size);
        await runner.RunAsync(Context.User.Id, image, request, new Replies(this), lifetime.ApplicationStopping);
    }

    /// <summary>
    ///     A followup sent while the deferred placeholder is still "thinking" can replace it and lose the ephemeral flag.
    ///     So the placeholder is settled first, without the reason (neutral text, then deleted), and the reason only goes
    ///     out once one of those worked. If neither did, nothing is sent and the caller logs the error.
    /// </summary>
    internal static async Task FailPrivatelyAsync(Func<Task> neutralise, Func<Task> delete, Func<Task> followUpPrivately)
    {
        var settled = false;
        try
        {
            await neutralise();
            settled = true;
        }
        catch (Exception)
        {
            // Deleting it settles it too.
        }

        try
        {
            await delete();
        }
        catch (Exception) when (settled)
        {
            // The neutral text stays up; the reason still goes out privately.
        }

        await followUpPrivately();
    }

    private sealed class Replies(SstvCommands module) : ISstvReplies
    {
        public Task RefuseAsync(string message) =>
            module.RespondAsync(InteractionCallback.Message(Private(message)));

        public Task AcknowledgeAsync(CancellationToken cancellationToken) =>
            module.RespondAsync(InteractionCallback.DeferredMessage(), cancellationToken: cancellationToken);

        public Task SendVideoAsync(string caption, byte[] video) =>
            module.ModifyResponseAsync(message =>
            {
                message.Content = caption;
                message.Attachments = [new AttachmentProperties("sstv.mp4", new MemoryStream(video))];
            });

        public Task FailAsync(string message) =>
            FailPrivatelyAsync(
                () => module.ModifyResponseAsync(m => m.Content = "That transmission didn't come through."),
                () => module.DeleteResponseAsync(),
                () => module.FollowupAsync(Private(message)));

        private static InteractionMessageProperties Private(string content) =>
            new() { Content = content, Flags = MessageFlags.Ephemeral };
    }
}
