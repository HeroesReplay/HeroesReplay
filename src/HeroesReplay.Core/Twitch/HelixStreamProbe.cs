using System;
using System.Net.Http;
using HeroesReplay.Core.Obs;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;

namespace HeroesReplay.Core.Twitch;

/// <summary>
/// Asks Twitch Helix <c>GET streams?user_login=&lt;Twitch:Channel&gt;</c> whether the channel is
/// live (#654), with <c>Twitch:ClientId</c> and <c>Twitch:AccessToken</c>. Any token works for
/// that read. A missing setting, a refused token, a timeout, or an answer it cannot read is null,
/// so the caller does nothing; a change between readable and not is logged once.
/// </summary>
internal sealed class HelixStreamProbe : ITwitchStreamProbe
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly TwitchSettings settings;
    private readonly ILogger logger;
    private bool? lastReadable;

    public HelixStreamProbe(TwitchSettings settings, ILogger logger)
    {
        this.settings = settings;
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public bool? IsLive()
    {
        if (
            string.IsNullOrWhiteSpace(settings?.Channel)
            || string.IsNullOrWhiteSpace(settings.ClientId)
            || string.IsNullOrWhiteSpace(settings.AccessToken)
        )
        {
            return Unreadable(
                "Twitch:Channel, Twitch:ClientId or Twitch:AccessToken is not set.",
                null
            );
        }

        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                "https://api.twitch.tv/helix/streams?user_login="
                    + Uri.EscapeDataString(settings.Channel.Trim())
            );
            request.Headers.Add("Client-Id", settings.ClientId);
            request.Headers.Add("Authorization", "Bearer " + settings.AccessToken);
            using HttpResponseMessage response = Client.Send(request);
            if (!response.IsSuccessStatusCode)
            {
                return Unreadable("Helix answered " + (int)response.StatusCode + ".", null);
            }

            using var reader = new System.IO.StreamReader(response.Content.ReadAsStream());
            bool? live = Parse(reader.ReadToEnd());
            if (live == null)
            {
                return Unreadable("Helix sent an answer without a data list.", null);
            }

            if (lastReadable != true)
            {
                lastReadable = true;
                logger.LogInformation(
                    "Twitch live check: Helix says {Channel} is {State}.",
                    settings.Channel,
                    live.Value ? "live" : "offline"
                );
            }

            return live;
        }
        catch (Exception e)
        {
            return Unreadable("The Helix request failed: " + e.Message, e);
        }
    }

    /// <summary>The Helix <c>streams</c> answer: live when a stream of type live is listed.</summary>
    internal static bool? Parse(string json)
    {
        try
        {
            if (JObject.Parse(json)["data"] is not JArray data)
            {
                return null;
            }

            foreach (JToken stream in data)
            {
                if (string.Equals((string)stream["type"], "live", StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private bool? Unreadable(string why, Exception e)
    {
        if (lastReadable != false)
        {
            lastReadable = false;
            logger.LogWarning(
                e,
                "Twitch live check could not ask Helix, so a stream Twitch does not show is not detected until it can. {Why}",
                why
            );
        }

        return null;
    }
}
