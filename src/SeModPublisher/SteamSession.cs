using Steamworks;

namespace SeModPublisher;

internal sealed record WorkshopItem(
    ulong Id, string Title, ulong Owner, uint AppId, Visibility Visibility,
    IReadOnlyList<string> Tags, string Metadata, DateTimeOffset Updated, long Size, bool Banned);

internal sealed record ItemUpdate(
    ulong Id,
    string ContentFolder,
    string? Preview,
    IReadOnlyList<string> Tags,
    string Metadata,
    Visibility? Visibility,
    string? Title,
    string? Description,
    string ChangeNote);

/// <summary>
/// Steamworks through the Steam client that is already running and logged in: no credentials of our own.
/// The process presents itself as Space Engineers (app 244850), as the game and SEWorkshopTool do.
/// </summary>
internal sealed class SteamSession : IDisposable
{
    public const uint SpaceEngineersAppId = 244850;

    public ulong User { get; }
    public string PersonaName { get; }

    SteamSession(ulong user, string persona) { User = user; PersonaName = persona; }

    public static SteamSession Open()
    {
        // SteamAPI_Init reads the app ID from steam_appid.txt in the working directory or from these variables.
        SetNativeEnvironment("SteamAppId", SpaceEngineersAppId.ToString());
        SetNativeEnvironment("SteamGameId", SpaceEngineersAppId.ToString());

        try
        {
            if (!Packsize.Test() || !DllCheck.Test())
                throw new UserException("Steamworks.NET and the native steam_api library do not match (broken install)");
        }
        catch (DllNotFoundException e) { throw new UserException($"native Steam API library not found next to the tool: {e.Message}"); }

        string message;
        ESteamAPIInitResult result;
        using (NativeOutput.Silence()) result = SteamAPI.InitEx(out message);
        if (result != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
        {
            var hint = result switch
            {
                ESteamAPIInitResult.k_ESteamAPIInitResult_NoSteamClient => "start the Steam client and log in",
                ESteamAPIInitResult.k_ESteamAPIInitResult_VersionMismatch => "update the Steam client",
                _ => "is the Steam client running and logged in, with Space Engineers in the library?",
            };
            throw new UserException($"cannot connect to Steam ({message.Trim()}): {hint}");
        }
        if (!SteamUser.BLoggedOn())
        {
            SteamAPI.Shutdown();
            throw new UserException("Steam is running but offline: go online and retry");
        }
        return new SteamSession(SteamUser.GetSteamID().m_SteamID, SteamFriends.GetPersonaName());
    }

    public void Dispose() => SteamAPI.Shutdown();

    // On Unix, Environment.SetEnvironmentVariable only changes .NET's own copy; native getenv() does not see it.
    static void SetNativeEnvironment(string name, string value)
    {
        Environment.SetEnvironmentVariable(name, value);
        if (!OperatingSystem.IsWindows() && setenv(name, value, 1) != 0)
            throw new UserException($"cannot set {name} for the Steam API");
    }

    [System.Runtime.InteropServices.DllImport("libc", SetLastError = true)]
    static extern int setenv(string name, string value, int overwrite);

    public async Task<IReadOnlyDictionary<ulong, WorkshopItem>> GetItems(IReadOnlyCollection<ulong> ids)
    {
        var result = new Dictionary<ulong, WorkshopItem>();
        if (ids.Count == 0) return result;
        var q = SteamUGC.CreateQueryUGCDetailsRequest(ids.Select(i => new PublishedFileId_t(i)).ToArray(), (uint)ids.Count);
        foreach (var item in await RunQuery(q).ConfigureAwait(false)) result[item.Id] = item;
        return result;
    }

    /// <summary>Every Space Engineers item the logged-in account has published (all visibilities: it is our own list).</summary>
    public async Task<IReadOnlyList<WorkshopItem>> GetMyItems()
    {
        var all = new List<WorkshopItem>();
        var account = new CSteamID(User).GetAccountID();
        for (uint page = 1; page <= 50; page++)
        {
            var q = SteamUGC.CreateQueryUserUGCRequest(account, EUserUGCList.k_EUserUGCList_Published,
                EUGCMatchingUGCType.k_EUGCMatchingUGCType_Items, EUserUGCListSortOrder.k_EUserUGCListSortOrder_CreationOrderDesc,
                new AppId_t(SpaceEngineersAppId), new AppId_t(SpaceEngineersAppId), page);
            var items = await RunQuery(q);
            all.AddRange(items);
            if (items.Count < Constants.kNumUGCResultsPerPage) break;
        }
        return all;
    }

    async Task<List<WorkshopItem>> RunQuery(UGCQueryHandle_t q)
    {
        var result = new List<WorkshopItem>();
        try
        {
            SteamUGC.SetReturnMetadata(q, true);
            SteamUGC.SetAllowCachedResponse(q, 0);
            var res = await Await<SteamUGCQueryCompleted_t>(SteamUGC.SendQueryUGCRequest(q), TimeSpan.FromSeconds(60));
            if (res.m_eResult != EResult.k_EResultOK) throw new UserException($"Workshop query failed: {Name(res.m_eResult)}");
            for (uint i = 0; i < res.m_unNumResultsReturned; i++)
            {
                if (!SteamUGC.GetQueryUGCResult(q, i, out var d) || d.m_eResult != EResult.k_EResultOK) continue;
                SteamUGC.GetQueryUGCMetadata(q, i, out var meta, Constants.k_cchDeveloperMetadataMax);
                result.Add(new WorkshopItem(
                    d.m_nPublishedFileId.m_PublishedFileId, d.m_rgchTitle, d.m_ulSteamIDOwner, d.m_nConsumerAppID.m_AppId,
                    FromSteam(d.m_eVisibility),
                    d.m_rgchTags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                    meta ?? "", DateTimeOffset.FromUnixTimeSeconds(d.m_rtimeUpdated), d.m_nFileSize, d.m_bBanned));
            }
        }
        finally { SteamUGC.ReleaseQueryUGCRequest(q); }
        return result;
    }

    public async Task<ulong> CreateItem()
    {
        var res = await Await<CreateItemResult_t>(
            SteamUGC.CreateItem(new AppId_t(SpaceEngineersAppId), EWorkshopFileType.k_EWorkshopFileTypeCommunity), TimeSpan.FromMinutes(2));
        if (res.m_eResult != EResult.k_EResultOK) throw new UserException($"creating the Workshop item failed: {Name(res.m_eResult)}");
        if (res.m_bUserNeedsToAcceptWorkshopLegalAgreement) Console.WriteLine(LegalAgreementNote(res.m_nPublishedFileId.m_PublishedFileId));
        return res.m_nPublishedFileId.m_PublishedFileId;
    }

    public async Task<bool> Submit(ItemUpdate u, Action<string, ulong, ulong> progress)
    {
        var h = SteamUGC.StartItemUpdate(new AppId_t(SpaceEngineersAppId), new PublishedFileId_t(u.Id));
        Require(SteamUGC.SetItemTags(h, u.Tags.ToList()), "tags");
        if (u.Title != null) Require(SteamUGC.SetItemTitle(h, u.Title), "title");
        if (!string.IsNullOrWhiteSpace(u.Description)) Require(SteamUGC.SetItemDescription(h, u.Description), "description");
        if (u.Visibility is { } v) Require(SteamUGC.SetItemVisibility(h, ToSteam(v)), "visibility");
        Require(SteamUGC.SetItemContent(h, u.ContentFolder), "content folder");
        if (u.Preview != null) Require(SteamUGC.SetItemPreview(h, u.Preview), "preview image");
        Require(SteamUGC.SetItemMetadata(h, u.Metadata), "metadata");

        var res = await Await<SubmitItemUpdateResult_t>(SteamUGC.SubmitItemUpdate(h, u.ChangeNote), TimeSpan.FromHours(1), () =>
        {
            var status = SteamUGC.GetItemUpdateProgress(h, out var done, out var total);
            progress(StatusName(status), done, total);
        });
        if (res.m_eResult != EResult.k_EResultOK) throw new UserException($"Steam rejected the update: {Name(res.m_eResult)}");
        if (res.m_bUserNeedsToAcceptWorkshopLegalAgreement) Console.WriteLine(LegalAgreementNote(u.Id));
        return true;
    }

    public static string ItemUrl(ulong id) => $"https://steamcommunity.com/sharedfiles/filedetails/?id={id}";

    static string LegalAgreementNote(ulong id) =>
        $"Steam: accept the Workshop legal agreement before the item can be seen by others: {ItemUrl(id)}";

    static void Require(bool ok, string what)
    {
        if (!ok) throw new UserException($"Steam refused the {what} (too long, missing file or bad value?)");
    }

    static async Task<T> Await<T>(SteamAPICall_t call, TimeSpan timeout, Action? tick = null) where T : struct
    {
        if (call == SteamAPICall_t.Invalid) throw new UserException($"Steam refused the request ({typeof(T).Name})");
        var tcs = new TaskCompletionSource<T>();
        using var cr = CallResult<T>.Create((r, ioFailure) =>
        {
            if (ioFailure) tcs.TrySetException(new UserException("lost contact with Steam during the request"));
            else tcs.TrySetResult(r);
        });
        cr.Set(call);
        var deadline = DateTime.UtcNow + timeout;
        var lastTick = DateTime.MinValue;
        while (!tcs.Task.IsCompleted)
        {
            SteamAPI.RunCallbacks();
            if (DateTime.UtcNow > deadline) throw new UserException($"Steam did not answer within {timeout} ({typeof(T).Name})");
            if (tick != null && DateTime.UtcNow - lastTick > TimeSpan.FromMilliseconds(250)) { tick(); lastTick = DateTime.UtcNow; }
            await Task.Delay(50);
        }
        return await tcs.Task;
    }

    static string Name(EResult r) => r.ToString().Replace("k_EResult", "");

    static string StatusName(EItemUpdateStatus s) => s switch
    {
        EItemUpdateStatus.k_EItemUpdateStatusPreparingConfig => "preparing",
        EItemUpdateStatus.k_EItemUpdateStatusPreparingContent => "preparing content",
        EItemUpdateStatus.k_EItemUpdateStatusUploadingContent => "uploading content",
        EItemUpdateStatus.k_EItemUpdateStatusUploadingPreviewFile => "uploading preview",
        EItemUpdateStatus.k_EItemUpdateStatusCommittingChanges => "committing",
        _ => "waiting",
    };

    static Visibility FromSteam(ERemoteStoragePublishedFileVisibility v) => v switch
    {
        ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPublic => Visibility.Public,
        ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityFriendsOnly => Visibility.FriendsOnly,
        ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityUnlisted => Visibility.Unlisted,
        _ => Visibility.Private,
    };

    static ERemoteStoragePublishedFileVisibility ToSteam(Visibility v) => v switch
    {
        Visibility.Public => ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPublic,
        Visibility.FriendsOnly => ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityFriendsOnly,
        Visibility.Unlisted => ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityUnlisted,
        _ => ERemoteStoragePublishedFileVisibility.k_ERemoteStoragePublishedFileVisibilityPrivate,
    };
}
