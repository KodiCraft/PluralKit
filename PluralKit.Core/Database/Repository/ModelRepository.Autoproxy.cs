using Dapper;

using SqlKata;

namespace PluralKit.Core;

public partial class ModelRepository
{
    /// <summary>
    /// InsertAutoproxy will set new autoproxy settings <em>at the current scope</em>, overriding those at higher scopes.
    /// If settings already exist at the current scope, they are updated. <em>This will have no visible effect if an override
    /// exists at a narrower scope than the one specified.</em>
    /// <br/>
    /// For changing existing autoproxy settings in the current applicable scope, see <cref>UpdateAutoproxy</cref>.
    /// <br/>
    /// For removing current scope overrides, falling back to the higher applicable scope, see <cref>RemoveAutoproxy</cref>.
    /// <br/>
    /// For reference: The default behavior before scoped autoproxying was implemented was to always handle everything
    /// at the guild scope.
    /// </summary>
    public Task<AutoproxySettings> InsertAutoproxy(SystemId system, ulong? guildId, ulong? channelId, AutoproxyPatch patch)
    {
        var locationStr = guildId != null ? "guild" : (channelId != null ? "channel" : "global");
        _logger.Information("Set autoproxy for {SystemId} in location {location}: {@AutoproxyPatch}", system, locationStr, patch);

        var query = patch.Apply(new Query("autoproxy")
            .Where("system", system)
            .Where("guild_id", guildId ?? 0)
            .Where("channel_id", channelId ?? 0)
        );
        _ = _dispatch.Dispatch(system, guildId, channelId, patch);
        return _db.QueryFirst<AutoproxySettings>(query, "returning *");
    }

    /// <summary>
    /// Updates the autoproxy settings at the narrowest currently defined applicable override.
    /// <br/>
    /// This is to say, for example, if this system has an override in the current server but <em>not</em> the current channel,
    /// this method will update the server override at the server level and will not introduce a new override at the
    /// channel level. It should be called for autoproxy updates that aren't explicitly invoked by the end user.
    /// </summary>
    public async Task<AutoproxySettings> UpdateAutoproxy(SystemId system, ulong? guildId, ulong? channelId,
                                                   AutoproxyPatch patch)
    {
        var locationStr = guildId != null ? "guild" : (channelId != null ? "channel" : "global");
        _logger.Information("Trying to update autoproxy for {SystemId} in location {location}: {@AutoproxyPatch}", system, locationStr, patch);
        
        var (newGuildId, newChannelId) = await GetCurrentAutoproxyScope(system, guildId, channelId);

        return await InsertAutoproxy(system, newGuildId, newChannelId, patch);
    }

    /// <summary>
    /// Removes the autoproxy override set at the specified scope. This makes autoproxy fall back on the next wider scope,
    /// if any.
    /// </summary>
    /// <returns>
    /// The number of settings affected, should be 1 if a setting existed at this scope and 0 otherwise.
    /// </returns>
    public Task<int> RemoveAutoproxy(SystemId system, ulong? guildId, ulong? channelId)
    {
        var locationStr = guildId != null ? "guild" : (channelId != null ? "channel" : "global");
        _logger.Information("Removed autoproxy for {SystemId} in location {location}", system, locationStr);
        
        return _db.ExecuteQuery(
            new Query("autoproxy")
                .Where("system", system)
                .Where("guild_id", guildId ?? 0)
                .Where("channel_id", channelId ?? 0)
                .AsDelete()
        );
    }

    /// <summary>
    /// Returns the narrowest autoproxy settings of the given system for the specified scope. Meaning that if an
    /// override is set in the current channel, the channel setting will be used. If an override is set in the current
    /// guild, the guild setting will be used. Otherwise the global setting (if any) will be used.
    /// </summary>
    public async Task<AutoproxySettings> GetAutoproxySettings(SystemId system, ulong? guildId, ulong? channelId) => 
        await _db.QueryFirst<AutoproxySettings>(new Query("autoproxy")
            .Where("system", system)
            .WhereIn("guild_id", new List<ulong> {guildId ?? 0, 0})
            .WhereIn("channel_id", new List<ulong> {channelId ?? 0, 0})
            .OrderByDesc("guild_id + channel_id")
        );
    
    public async Task<(ulong?, ulong?)> GetCurrentAutoproxyScope(SystemId system, ulong? guildId, ulong? channelId) => await _db.QueryFirst<(ulong, ulong)>(new Query("autoproxy")
        .Where("system", system)
        .Where("guild_id", guildId ?? 0)
        .Where("channel_id", channelId ?? 0)
        .Select("guild_id", "channel_id")
    );
}