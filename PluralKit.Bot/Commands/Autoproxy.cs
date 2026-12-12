using NodaTime;

using Myriad.Builders;
using Myriad.Types;

using PluralKit.Core;

namespace PluralKit.Bot;

public class Autoproxy
{
    private readonly IClock _clock;
    
    public Autoproxy(IClock clock)
    {
        _clock = clock;
    }

    public async Task SetAutoproxyMode(Context ctx)
    {
        // no need to check account here, it's already done at CommandTree

        var settings = await ctx.Repository.GetAutoproxySettings(ctx.System.Id, ctx.Guild.Id, ctx.Channel.Id);
        
        // Possible formulations
        // - reset [id] [-c] :: resets, optionally in the target
        // - <mode> [id] [-c] :: sets, optionally in the target, <mode> can also be a member
        // - [id] [-c] :: gets, optionally in the target
        if (ctx.Match("reset", "remove", "cancel", "stop"))
            await AutoproxyReset(ctx);
        if (ctx.Match("off", "no", "disable")) // Some verbs from here now go to reset instead of off, might not be desirable?
            await AutoproxyOff(ctx);
        else if (ctx.Match("latch", "last", "proxy", "stick", "sticky", "l"))
            await AutoproxyLatch(ctx);
        else if (ctx.Match("front", "fronter", "switch", "f"))
            await AutoproxyFront(ctx);
        else if (ctx.Match("member"))
            throw new PKSyntaxError($"Member-mode autoproxy must target a specific member. Use the `{ctx.DefaultPrefix}autoproxy <member>` command, where `member` is the name or ID of a member in your system.");
        else if (await ctx.MatchMember() is PKMember member)
            await AutoproxyMember(ctx, member);
        else if (!ctx.HasNext())
            await ctx.Reply(embed: await CreateAutoproxyStatusEmbed(ctx, settings));
        else
            throw new PKSyntaxError($"Invalid autoproxy mode {ctx.PopArgument().AsCode()}.");
    }

    /// <summary>
    /// Reads arguments of the form "[id] [-c]" into a target, falling back on the current target if unspecified.
    /// For backwards compatibility, unless -c is specified the target is always only a guild.
    /// </summary>
    /// <returns>
    /// Pair of guild_id and channel_id
    /// </returns>
    private async Task<(ulong?, ulong?)> ParseTarget(Context ctx)
    {
        if (!ctx.HasNext())
            return (ctx.Guild.Id, null);
        if (ctx.Match("-c", "--channel"))
            return (ctx.Guild.Id, ctx.Channel.Id);
        var maybeGuild = await ctx.MatchGuild();
        if (maybeGuild != null)
            return (maybeGuild.Id, null);
        var maybeChannel = await ctx.MatchChannel();
        if (maybeChannel != null)
            return (maybeChannel.GuildId, maybeChannel.Id);
        // If we got here, this means that the user either made a typo or is
        // adding unknown trailing arguments. Not sure what the best approach is here.
        return (null, null);
    }

    private async Task<string> FormatTarget(ulong? guildId, ulong? channelId, Context ctx)
    {
        if (channelId != null)
        {
            if (channelId == ctx.Channel.Id)
            {
                return "this channel";
            }
            else
            {
                return "#" + (await ctx.Rest.GetChannel(channelId.Value)).Name.EscapeMarkdown();
            }
        }

        if (guildId != null)
        {
            return guildId == ctx.Guild.Id ? "this server" : (await ctx.Rest.GetGuild(guildId.Value)).Name.EscapeMarkdown();
        }

        return "your system";
    }

    private string FormatTargetForCmd(ulong? guildId, ulong? channelId)
    {
        if (channelId != null)
            return channelId + " -c";
        return guildId != null ? guildId.ToString() : "global"; // Doesn't actually have meaning, just an explicit marker that would fail to be parsed as a guild
    }

    private string FormatSettings(AutoproxySettings settings)
    {
        if (settings.AutoproxyMode == AutoproxyMode.Off)
            return "off";
        if (settings.AutoproxyMode == AutoproxyMode.Latch)
            return "set to latch";
        if (settings.AutoproxyMode == AutoproxyMode.Front)
            return "set to current fronter";
        if (settings.AutoproxyMode == AutoproxyMode.Member)
            return "set to member";
        return "unknown"; // Maybe ought to be a runtime error
    }
    
    private async Task AutoproxyReset(Context ctx)
    {
        var (guildId, channelId) = await ParseTarget(ctx);
        var affected = await ResetAutoproxy(ctx.System.Id, guildId, channelId, ctx);
        var newSettings = await ctx.Repository.GetAutoproxySettings(ctx.System.Id, guildId, channelId);
        var (nGuildId, nChannelId) = await ctx.Repository.GetCurrentAutoproxyScope(ctx.System.Id, guildId, channelId);
        if (affected == 0)
        {
            await ctx.Reply(
                $"{Emojis.Note} No autoproxy override set in {await FormatTarget(guildId, channelId, ctx)}. Autoproxy is currently {FormatSettings(newSettings)} in {await FormatTarget(nGuildId, nChannelId, ctx)}"
                );
        }
        else
        {
            await ctx.Reply(
                $"{Emojis.Success} Removed autoproxy override in {await FormatTarget(guildId, channelId, ctx)}. Autoproxy is currently {FormatSettings(newSettings)} in {await FormatTarget(nGuildId, nChannelId, ctx)}"
                );
        }
    }

    private async Task AutoproxyOff(Context ctx)
    {
        var (guildId, channelId) = await ParseTarget(ctx);
        var settings = await ctx.Repository.GetAutoproxySettings(ctx.System.Id, guildId, channelId);
        var (cGuildId, cChannelId) = await ctx.Repository.GetCurrentAutoproxyScope(ctx.System.Id, ctx.Guild.Id, ctx.Channel.Id);
        if (settings.AutoproxyMode == AutoproxyMode.Off)
        {
            // If there is an override being applied underneath this one right now, we should report it to avoid confusion
            if ((guildId == null && cGuildId != null) || (cGuildId == null && cChannelId != null))
                await ctx.Reply(
                    $"{Emojis.Note} Autoproxy is already off in {await FormatTarget(guildId, channelId, ctx)}. Autoproxy is currently {FormatSettings(settings)} in {await FormatTarget(cGuildId, cChannelId, ctx)}");
            else
                await ctx.Reply(
                    $"{Emojis.Note} Autoproxy is already off in {await FormatTarget(guildId, channelId, ctx)}.");
        }
        else
        {
            await SetAutoproxy(ctx, guildId, channelId, AutoproxyMode.Off, null);
            if ((guildId == null && cGuildId != null) || (cGuildId == null && cChannelId != null))
                await ctx.Reply(
                    $"{Emojis.Success} Autoproxy turned off in {await FormatTarget(guildId, channelId, ctx)}. Autoproxy is currently {FormatSettings(settings)} in {await FormatTarget(cGuildId, cChannelId, ctx)}");
            else
                await ctx.Reply(
                    $"{Emojis.Success} Autoproxy turned off in {await FormatTarget(guildId, channelId, ctx)}.");
        }
    }

    private async Task AutoproxyLatch(Context ctx)
    {
        var (guildId, channelId) = await ParseTarget(ctx);
        var settings = await ctx.Repository.GetAutoproxySettings(ctx.System.Id, guildId, channelId);
        var (cGuildId, cChannelId) = await ctx.Repository.GetCurrentAutoproxyScope(ctx.System.Id, ctx.Guild.Id, ctx.Channel.Id);
        if (settings.AutoproxyMode == AutoproxyMode.Latch)
        {
            // If there is an override being applied underneath this one right now, we should report it to avoid confusion
            if ((guildId == null && cGuildId != null) || (cGuildId == null && cChannelId != null))
                await ctx.Reply(
                    $"{Emojis.Note} Autoproxy is already set to latch in {await FormatTarget(guildId, channelId, ctx)}. Autoproxy is currently {FormatSettings(settings)} in {await FormatTarget(cGuildId, cChannelId, ctx)}, use `{ctx.DefaultPrefix}autoproxy reset {FormatTargetForCmd(cGuildId, cChannelId)}` to remove override.");
            else
                await ctx.Reply(
                    $"{Emojis.Note} Autoproxy is already set to latch in {await FormatTarget(guildId, channelId, ctx)}. Use `{ctx.DefaultPrefix}autoproxy reset {FormatTargetForCmd(guildId, channelId)}` to remove override");
        }
        else
        {
            await SetAutoproxy(ctx, guildId, channelId, AutoproxyMode.Latch, null);
            if ((guildId == null && cGuildId != null) || (cGuildId == null && cChannelId != null))
                await ctx.Reply(
                    $"{Emojis.Success} Autoproxy set to latch mode in {await FormatTarget(guildId, channelId, ctx)}. Messages will now be autoproxied using the *last-proxied member*. Autoproxy is currently {FormatSettings(settings)} in {await FormatTarget(cGuildId, cChannelId, ctx)}");
            else
                await ctx.Reply(
                    $"{Emojis.Success} Autoproxy set to latch mode in {await FormatTarget(guildId, channelId, ctx)}. Messages will now be autoproxied using the *last-proxied member*.");
        }
    }

    private async Task AutoproxyFront(Context ctx)
    {
        var (guildId, channelId) = await ParseTarget(ctx);
        var settings = await ctx.Repository.GetAutoproxySettings(ctx.System.Id, guildId, channelId);
        var (cGuildId, cChannelId) = await ctx.Repository.GetCurrentAutoproxyScope(ctx.System.Id, ctx.Guild.Id, ctx.Channel.Id);
        if (settings.AutoproxyMode == AutoproxyMode.Front)
        {
            // If there is an override being applied underneath this one right now, we should report it to avoid confusion
            if ((guildId == null && cGuildId != null) || (cGuildId == null && cChannelId != null))
                await ctx.Reply(
                    $"{Emojis.Note} Autoproxy is already set to front in {await FormatTarget(guildId, channelId, ctx)}. Autoproxy is currently {FormatSettings(settings)} in {await FormatTarget(cGuildId, cChannelId, ctx)}, use `{ctx.DefaultPrefix}autoproxy reset {FormatTargetForCmd(cGuildId, cChannelId)}` to remove override.");
            else
                await ctx.Reply(
                    $"{Emojis.Note} Autoproxy is already set to front in {await FormatTarget(guildId, channelId, ctx)}. Use `{ctx.DefaultPrefix}autoproxy reset {FormatTargetForCmd(guildId, channelId)}` to remove override.");
        }
        else
        {
            await SetAutoproxy(ctx, guildId, channelId, AutoproxyMode.Front, null);
            if ((guildId == null && cGuildId != null) || (cGuildId == null && cChannelId != null))
                await ctx.Reply(
                    $"{Emojis.Success} Autoproxy set to front mode in {await FormatTarget(guildId, channelId, ctx)}. Messages will now be autoproxied using the *current first fronter* if any. Autoproxy is currently {FormatSettings(settings)} in {await FormatTarget(cGuildId, cChannelId, ctx)}");
            else
                await ctx.Reply(
                    $"{Emojis.Success} Autoproxy set to front mode in {await FormatTarget(guildId, channelId, ctx)}. Messages will now be autoproxied using the *current first fronter* if any.");
        }
    }

    private async Task AutoproxyMember(Context ctx, PKMember member)
    {
        ctx.CheckOwnMember(member);

        var (guildId, channelId) = await ParseTarget(ctx);
        var settings = await ctx.Repository.GetAutoproxySettings(ctx.System.Id, guildId, channelId);
        var (cGuildId, cChannelId) = await ctx.Repository.GetCurrentAutoproxyScope(ctx.System.Id, ctx.Guild.Id, ctx.Channel.Id);
        if (settings.AutoproxyMode == AutoproxyMode.Member && settings.AutoproxyMember == member.Id)
        {
            // If there is an override being applied underneath this one right now, we should report it to avoid confusion
            if ((guildId == null && cGuildId != null) || (cGuildId == null && cChannelId != null))
                await ctx.Reply(
                    $"{Emojis.Note} Autoproxy is already set to **{member.NameFor(ctx)}** in {await FormatTarget(guildId, channelId, ctx)}. Autoproxy is currently {FormatSettings(settings)} in {await FormatTarget(cGuildId, cChannelId, ctx)}, use `{ctx.DefaultPrefix}autoproxy reset {FormatTargetForCmd(cGuildId, cChannelId)}` to remove override.");
            else
                await ctx.Reply(
                    $"{Emojis.Note} Autoproxy is already set to **{member.NameFor(ctx)}** in {await FormatTarget(guildId, channelId, ctx)}. Use `{ctx.DefaultPrefix}autoproxy reset {FormatTargetForCmd(guildId, channelId)}` to remove override.");
        }
        else
        {
            await SetAutoproxy(ctx, guildId, channelId, AutoproxyMode.Member, member.Id);
            if ((guildId == null && cGuildId != null) || (cGuildId == null && cChannelId != null))
                await ctx.Reply(
                    $"{Emojis.Success} Autoproxy set to **{member.NameFor(ctx)}** mode in {await FormatTarget(guildId, channelId, ctx)}. Messages will now be autoproxied using the *current first fronter* if any. Autoproxy is currently {FormatSettings(settings)} in {await FormatTarget(cGuildId, cChannelId, ctx)}");
            else
                await ctx.Reply(
                    $"{Emojis.Success} Autoproxy set to **{member.NameFor(ctx)}** mode in {await FormatTarget(guildId, channelId, ctx)}. Messages will now be autoproxied using the *current first fronter* if any.");
        }
    }

    private async Task<Embed> CreateAutoproxyStatusEmbed(Context ctx, AutoproxySettings settings)
    {
        var commandList = $"**{ctx.DefaultPrefix}autoproxy latch** - Autoproxies as last-proxied member"
                        + $"\n**{ctx.DefaultPrefix}autoproxy front** - Autoproxies as current (first) fronter"
                        + $"\n**{ctx.DefaultPrefix}autoproxy <member>** - Autoproxies as a specific member";
        var eb = new EmbedBuilder()
            .Title($"Current autoproxy status (for {ctx.Guild.Name.EscapeMarkdown()})");

        var sw = await ctx.Repository.GetLatestSwitch(ctx.System.Id);
        var fronters = sw == null ? new() : await ctx.Database.Execute(c => ctx.Repository.GetSwitchMembers(c, sw.Id)).ToListAsync();
        var latchTimeout = ctx.Config.LatchTimeout.HasValue ? Duration.FromSeconds(ctx.Config.LatchTimeout.Value) : ProxyMatcher.DefaultLatchExpiryTime;

        var relevantMember = settings.AutoproxyMode switch
        {
            AutoproxyMode.Front => fronters.Count > 0 ? fronters[0] : null,
            AutoproxyMode.Member when settings.AutoproxyMember.HasValue => await ctx.Repository.GetMember(settings.AutoproxyMember.Value),
            AutoproxyMode.Latch when settings.AutoproxyMember.HasValue && ctx.Config.LatchTimeout == 0 => await ctx.Repository.GetMember(settings.AutoproxyMember.Value),
            AutoproxyMode.Latch when settings.AutoproxyMember.HasValue =>
                _clock.GetCurrentInstant() - settings.LastLatchTimestamp > latchTimeout
                    ? null
                    : await ctx.Repository.GetMember(settings.AutoproxyMember.Value),

            _ => null
        };

        switch (settings.AutoproxyMode)
        {
            case AutoproxyMode.Off:
                eb.Description($"Autoproxy is currently **off** in this server. To enable it, use one of the following commands:\n{commandList}");
                break;
            case AutoproxyMode.Front:
                {
                    if (fronters.Count == 0)
                    {
                        eb.Description($"Autoproxy is currently set to **front mode** in this server, but there are currently no fronters registered. Use the `{ctx.DefaultPrefix}switch` command to log a switch.");
                    }
                    else
                    {
                        if (relevantMember == null)
                            throw new ArgumentException("Attempted to print member autoproxy status, but the linked member ID wasn't found in the database. Should be handled appropriately.");
                        eb.Description($"Autoproxy is currently set to **front mode** in this server. The current (first) fronter is **{relevantMember.NameFor(ctx).EscapeMarkdown()}** (`{relevantMember.DisplayHid(ctx.Config)}`). To disable, type `{ctx.DefaultPrefix}autoproxy off`.");
                    }

                    break;
                }
            case AutoproxyMode.Member:
                {
                    if (relevantMember == null)
                        // just pretend autoproxy is off if the member was deleted
                        // ideally we would set it to off in the database though...
                        eb.Description($"Autoproxy is currently **off** in this server. To enable it, use one of the following commands:\n{commandList}");
                    else
                        eb.Description($"Autoproxy is active for member **{relevantMember.NameFor(ctx)}** (`{relevantMember.DisplayHid(ctx.Config)}`) in this server. To disable, type `{ctx.DefaultPrefix}autoproxy off`.");

                    break;
                }
            case AutoproxyMode.Latch:
                if (relevantMember == null)
                    eb.Description($"Autoproxy is currently set to **latch mode**, meaning the *last-proxied member* will be autoproxied. **No member is currently latched.** To disable, type `{ctx.DefaultPrefix}autoproxy off`.");
                else
                    eb.Description($"Autoproxy is currently set to **latch mode**, meaning the *last-proxied member* will be autoproxied. The currently latched member is **{relevantMember.NameFor(ctx)}** (`{relevantMember.DisplayHid(ctx.Config)}`). To disable, type `{ctx.DefaultPrefix}autoproxy off`.");

                break;

            default: throw new ArgumentOutOfRangeException();
        }

        var allowAutoproxy = await ctx.Repository.GetAutoproxyEnabled(ctx.Author.Id);
        if (!allowAutoproxy)
            eb.Field(new Embed.Field("\u200b", $"{Emojis.Note} Autoproxy is currently **disabled** for your account (<@{ctx.Author.Id}>). To enable it, use `{ctx.DefaultPrefix}autoproxy account enable`."));

        return eb.Build();
    }

    private async Task SetAutoproxy(Context ctx, ulong? guildId, ulong? channelId, AutoproxyMode autoproxyMode, MemberId? autoproxyMember)
    {
        var patch = new AutoproxyPatch { AutoproxyMode = autoproxyMode, AutoproxyMember = autoproxyMember };
        await ctx.Repository.InsertAutoproxy(ctx.System.Id, guildId, channelId, patch);
    }

    private async Task<int> ResetAutoproxy(SystemId system, ulong? guildId, ulong? channelId, Context ctx)
    {
        return await ctx.Repository.RemoveAutoproxy(system, guildId, channelId);
    }
}