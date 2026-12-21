using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace VideoWall115;

internal enum CleanupMode { Off, Ask, Automatic }

internal sealed record CleanupOptions(CleanupMode Mode, int LimitMb, bool KeepLargestVideo, string ProtectedExtensions)
{
    internal static CleanupOptions Default { get; } = new(CleanupMode.Off, 20, true, ".srt,.ass,.ssa,.vtt,.sub");
    internal bool Valid => Enum.IsDefined(Mode) && LimitMb is >= 1 and <= 102400 &&
        ProtectedExtensions is { Length: <= 160 };
}

internal sealed record CloudFile(string Id, string ParentId, string Name, long? Size, string? PickCode = null)
{
    internal bool IsFolder => Size == null;
}

internal sealed class CloudCleanupClient(CoreWebView2 core, SitePolicy site, RunLog log)
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".ts", ".flv", ".m2ts", ".rmvb",
        ".mpg", ".mpeg", ".3gp", ".asf", ".vob",
    };

    internal static bool IsVideo(CloudFile file) =>
        !file.IsFolder && VideoExtensions.Contains(Path.GetExtension(file.Name));

    internal static CloudFile[] Candidates(IReadOnlyList<CloudFile> files, CleanupOptions options)
    {
        var protectedTypes = options.ProtectedExtensions.Split([',', '，', ';', '；', ' '],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(extension => extension.StartsWith('.') ? extension : "." + extension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var largestVideo = options.KeepLargestVideo
            ? files.Where(IsVideo)
                .OrderByDescending(file => file.Size).FirstOrDefault()
            : null;
        var threshold = options.LimitMb * 1024L * 1024;
        return files.Where(file => file.Size is >= 0 && file.Size < threshold && file != largestVideo &&
            !protectedTypes.Contains(Path.GetExtension(file.Name))).ToArray();
    }

    internal static string? HashOfMagnet(string address)
    {
        if (!address.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase))
            return null;
        foreach (var field in address[8..].Split('&'))
        {
            if (!field.StartsWith("xt=", StringComparison.OrdinalIgnoreCase))
                continue;
            var topic = Uri.UnescapeDataString(field[3..]).ToUpperInvariant();
            if (topic.StartsWith("URN:BTIH:"))
            {
                var digest = topic[9..];
                if (digest.Length == 40 && digest.All(Uri.IsHexDigit))
                    return digest.ToLowerInvariant();
                if (digest.Length == 32 && digest.All(c => c is >= 'A' and <= 'Z' or >= '2' and <= '7'))
                {
                    const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
                    var bytes = new byte[20];
                    var bits = 0;
                    var carry = 0;
                    var offset = 0;
                    foreach (var c in digest)
                    {
                        carry = (carry << 5) | alphabet.IndexOf(c);
                        bits += 5;
                        if (bits < 8)
                            continue;
                        bits -= 8;
                        bytes[offset++] = (byte)(carry >> bits);
                    }
                    return Convert.ToHexString(bytes).ToLowerInvariant();
                }
            }
            if (topic.StartsWith("URN:BTMH:1220") && topic.Length == 77 && topic[13..].All(Uri.IsHexDigit))
                return topic[13..].ToLowerInvariant();
        }
        return null;
    }

    internal async Task<CloudFile[]?> ListAsync(string folder, string stage, CancellationToken cancellation,
        string? onlyId = null, bool foldersOnly = false, bool newestPage = false)
    {
        if (!Id(folder))
            return null;
        const int limit = 200;
        var maxEntries = foldersOnly || onlyId != null ? 10000 : 3000;
        var rows = new List<CloudFile>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int? total = null;
        for (var offset = 0; offset <= maxEntries; offset += limit)
        {
            var query = $"aid=1&cid={folder}&show_dir=1&limit={limit}&offset={offset}&format=json";
            if (newestPage)
                query += "&o=user_utime&asc=0&fc_mix=1";
            var json = await FetchAsync(site.CloudFileEndpoint("/files?" + query), null, stage, cancellation);
            if (json is { } sorted && ErrorCode(sorted) == "20130827")
            {
                // The web file manager sends this response to its natural-sort listing service.
                if (!newestPage)
                    foreach (var (source, target) in new[] { ("order", "o"), ("is_asc", "asc"), ("fc_mix", "fc_mix") })
                        if (Field(sorted, source) is { Length: > 0 and <= 32 } value)
                            query += $"&{target}={Uri.EscapeDataString(value)}";
                json = await FetchAsync(site.CloudNaturalSortEndpoint(query), null, stage, cancellation);
            }
            if (json is not { } page)
                return null;
            if (!Successful(page))
                return Unavailable("listing_rejected", offset, code: ErrorCode(page));
            if (!int.TryParse(Field(page, "count"), out var count) || count < 0 ||
                !page.TryGetProperty("data", out var list) || list.ValueKind != JsonValueKind.Array)
                return Unavailable("invalid_page", offset);
            if (!newestPage && count > maxEntries)
                return Unavailable("listing_too_large", offset, count);
            if (total.HasValue && total != count)
                return Unavailable("count_changed", offset, count);
            total = count;
            foreach (var entry in list.EnumerateArray())
            {
                var fileId = Field(entry, "fid");
                var folderId = Field(entry, "cid");
                var name = Field(entry, "n");
                if (!string.IsNullOrEmpty(fileId) && !Id(fileId))
                    return Unavailable("invalid_file_id", offset, count);
                var isFile = Id(fileId) && fileId != "0";
                var parentId = isFile ? folderId : Field(entry, "pid");
                var id = isFile ? fileId : folderId;
                if (!Id(id) || id == "0" || !ids.Add(id!) || parentId != folder || string.IsNullOrEmpty(name))
                    return Unavailable("invalid_entry_or_parent", offset, count);
                // Index scans need folder identities only. Still count and validate every row.
                if ((foldersOnly && isFile) || (onlyId != null && onlyId != id))
                    continue;
                var code = isFile ? Field(entry, "pc") ?? Field(entry, "pick_code") : null;
                long? size = null;
                if (isFile)
                {
                    var rawSize = Field(entry, "s");
                    if (!Id(rawSize))
                        rawSize = Field(entry, "file_size") ?? Field(entry, "size");
                    if (!long.TryParse(rawSize, out var bytes) || bytes < 0)
                    {
                        // Keep the entry in the playback snapshot without treating it as ready.
                        if (!newestPage)
                            return Unavailable("invalid_size", offset, count);
                        bytes = 0;
                    }
                    size = bytes;
                }
                rows.Add(new CloudFile(id!, parentId, name, size, code));
            }
            if (ids.Count > count)
                return Unavailable("invalid_count", offset, count);
            if (newestPage || ids.Count == count || onlyId != null && rows.Count == 1)
                return rows.ToArray();
            if (list.GetArrayLength() != limit)
                return Unavailable("incomplete_page", offset, count);
        }
        return null;

        CloudFile[]? Unavailable(string reason, int offset, int? count = null, string? code = null)
        {
            log.Write("cloud_cleanup_listing_failed", new { stage, reason, offset, count, code });
            return null;
        }
    }

    internal async Task<string?> DownloadRootAsync(CancellationToken cancellation)
    {
        var entries = await ListAsync("0", "root", cancellation, foldersOnly: true);
        var folders = entries?.Where(entry => entry.Name == "云下载").ToArray();
        return folders is { Length: 1 } ? folders[0].Id : null;
    }

    internal Task<CloudFile[]?> RecentDownloadsAsync(string parent, CancellationToken cancellation) =>
        ListAsync(parent, "playback_first_page", cancellation, newestPage: true);

    internal async Task<CloudFile[]?> PlaybackFilesAsync(CloudFile target, CancellationToken cancellation)
    {
        if (!target.IsFolder)
            return [target];
        var files = new List<CloudFile>();
        var pending = new Queue<string>();
        var visited = new HashSet<string> { target.Id };
        pending.Enqueue(target.Id);
        while (pending.TryDequeue(out var id))
        {
            var items = await ListAsync(id, "playback_inventory", cancellation);
            if (items == null)
                return null;
            foreach (var item in items)
            {
                if (!item.IsFolder)
                    files.Add(item);
                else if (visited.Add(item.Id))
                {
                    if (visited.Count > 64)
                    {
                        log.Write("cloud_playback_scan_limit");
                        return [];
                    }
                    pending.Enqueue(item.Id);
                }
            }
        }
        return files.ToArray();
    }

    internal sealed record TaskLocation(string? EntryId, bool TransferComplete, bool InProgress, string? PickCode);

    internal static string? LinkHash(string address) =>
        address.StartsWith("ed2k:", StringComparison.OrdinalIgnoreCase) && DownloadLink.IsValid(address)
            ? address.Split('|')[4].ToLowerInvariant() : HashOfMagnet(address);

    private async Task<JsonElement?> TaskPageAsync(int page, bool unfinishedOnly, CancellationToken cancellation)
    {
        // Ask the official page's own client for task data. Its signing/session details stay in the page.
        var json = await EvaluateAsync($$"""
            return await new Promise(resolve => {
              const timer = setTimeout(() => resolve(null), 6000);
              function done(value) { clearTimeout(timer); resolve(value); }
              try {
                const client = window.Core?.OFFL5Plug?.GetDataCtl?.();
                if (!client || typeof client.list !== 'function') { done(null); return; }
                client.list(done, {{page}}, {{(unfinishedOnly ? 1 : 0)}});
              } catch (_) { done(null); }
            });
            """, cancellation);
        return json is { } reply && Successful(reply) && reply.TryGetProperty("tasks", out var list) &&
               list.ValueKind == JsonValueKind.Array ? reply : null;
    }

    internal async Task<TaskLocation?> FindTaskAsync(string hash, CancellationToken cancellation,
        string? receiptHash = null)
    {
        if (await TaskPageAsync(1, false, cancellation) is not { } first)
            return null;
        var matches = Matches(first);
        if (matches.Length == 0 && int.TryParse(Field(first, "page_count"), out var pages) && pages > 1)
        {
            // 115 places all unfinished/failed tasks before completed ones. Jump to the boundary
            // instead of walking potentially hundreds of history pages on every polling cycle.
            var size = first.GetProperty("tasks").GetArrayLength();
            if (size == 0 || await TaskPageAsync(1, true, cancellation) is not { } pending ||
                !int.TryParse(Field(pending, "count"), out var count) || count < 0)
                return null;
            var boundary = 1L + count / size;
            for (long number = Math.Max(2, boundary); number <= Math.Min(pages, boundary + 1); number++)
            {
                if (await TaskPageAsync((int)number, false, cancellation) is not { } next)
                    return null;
                matches = Matches(next);
                if (matches.Length > 0)
                    break;
            }
        }
        if (matches.Length != 1)
            return null;
        var task = matches[0];
        var id = Field(task, "file_id");
        var status = Field(task, "status");
        var move = Field(task, "move");
        var code = hash.Length == 32 ? Field(task, "pick_code") : null;
        if (site.PlayerForCode(code) == null)
            code = null;
        if (!Id(id) || id == "0")
            id = null;
        if (id == null && code == null)
            return null;
        return new TaskLocation(id, status == "2" && move == "1",
            status is "0" or "1" || status == "2" && move == "0", code);

        JsonElement[] Matches(JsonElement result) => result.GetProperty("tasks").EnumerateArray().Where(row =>
        {
            if (Field(row, "status") == "-1" || Field(row, "move") is "-1" or "2")
                return false;
            var taskHash = Field(row, "info_hash");
            if (taskHash?.Equals(hash, StringComparison.OrdinalIgnoreCase) == true ||
                receiptHash != null && receiptHash.Equals(taskHash, StringComparison.OrdinalIgnoreCase))
                return true;
            // The ED2K file digest and 115's task hash can differ.
            return hash.Length == 32 && Field(row, "url") is { Length: <= 8192 } url &&
                LinkHash(Uri.UnescapeDataString(url)) == hash;
        }).ToArray();
    }

    internal async Task<bool> RecycleAsync(string folder, IReadOnlyList<CloudFile> files, CancellationToken cancellation)
    {
        if (!Id(folder) || folder == "0" || files.Count is < 1 or > 100 ||
            files.Any(file => file.IsFolder || !Id(file.Id) || file.Id == "0" || file.ParentId != folder))
            return false;
        var ids = files.Select(file => file.Id).ToHashSet(StringComparer.Ordinal);
        if (ids.Count != files.Count)
            return false;

        // Same form as 115's recycle-bin confirmation, with only the individually verified files.
        var form = new Dictionary<string, string> { ["pid"] = folder, ["ignore_warn"] = "1" };
        for (var i = 0; i < files.Count; i++)
            form[$"fid[{i}]"] = files[i].Id;
        cancellation.ThrowIfCancellationRequested();
        var response = await EvaluateAsync($$"""
            if (typeof window.UA$?.ajax !== 'function') return { noClient: true };
            return await new Promise(resolve => {
              const timer = setTimeout(() => resolve(null), 7500);
              function done(reply) { clearTimeout(timer); resolve({reply}); }
              window.UA$.ajax({ url: '/rb/delete', type: 'POST', dataType: 'json',
                data: {{JsonSerializer.Serialize(form)}}, timeout: 6500,
                success: done, error: xhr => done(xhr?.responseJSON ?? null) });
            });
            """, cancellation);
        // Never replay a write after a failure, timeout or ambiguous response.
        var native = !(response is { } result && Field(result, "noClient") == "true");
        if (native)
            response = response is { } envelope && envelope.TryGetProperty("reply", out var data) &&
                data.ValueKind == JsonValueKind.Object ? data : null;
        else
        {
            using var content = new FormUrlEncodedContent(form);
            response = await FetchAsync(site.CloudFileEndpoint("/rb/delete"),
                await content.ReadAsStringAsync(cancellation), "recycle", cancellation);
        }
        if (response is not { } reply || !Successful(reply))
        {
            log.Write("cloud_cleanup_recycle_failed", new
            {
                native, reason = response == null ? "no_response" : "rejected",
                code = response is { } error ? ErrorCode(error) : null,
            });
            return false;
        }

        // A positive receipt can precede the directory update. Retry only the read.
        int? remaining = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(400 * attempt, cancellation);
            if (await ListAsync(folder, "recycle_verify", cancellation) is not { } current)
                continue;
            remaining = current.Count(file => ids.Contains(file.Id));
            if (remaining == 0)
                return true;
        }
        log.Write("cloud_cleanup_recycle_failed", new { native, reason = "unverified", remaining });
        return false;
    }

    private async Task<JsonElement?> FetchAsync(Uri uri, string? body, string stage, CancellationToken cancellation)
    {
        var options = new Dictionary<string, object>
        {
            ["credentials"] = "include", ["redirect"] = "error", ["cache"] = "no-store",
        };
        if (body != null)
        {
            options["method"] = "POST";
            options["body"] = body;
            options["headers"] = new Dictionary<string, string> { ["Content-Type"] = "application/x-www-form-urlencoded" };
        }
        var result = await EvaluateAsync($$"""
            try {
              const response = await fetch({{JsonSerializer.Serialize(uri.AbsoluteUri)}}, {
                ...{{JsonSerializer.Serialize(options)}}, signal: AbortSignal.timeout(6500)
              });
              if (!response.ok) return { status: response.status, failure: "http" };
              return { data: await response.text() };
            } catch (_) { return { failure: "fetch_failed" }; }
            """, cancellation);
        // Preserve integer file IDs beyond JavaScript's safe integer range.
        if (result is { } envelope && Field(envelope, "data") is { } text)
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    return document.RootElement.Clone();
            }
            catch (JsonException) { }
        }
        log.Write("cloud_cleanup_request_failed", new
        {
            stage, endpoint = uri.AbsolutePath,
            reason = result is { } failure ? Field(failure, "failure") ?? "invalid_response" : "page_unavailable",
            status = result is { } reply ? Field(reply, "status") : null,
        });
        return null;
    }

    private static string? ErrorCode(JsonElement page)
    {
        var code = Field(page, "errNo") ?? Field(page, "errno") ?? Field(page, "errcode") ?? Field(page, "code");
        return int.TryParse(code, out var number) ? number.ToString() : null;
    }

    private async Task<JsonElement?> EvaluateAsync(string body, CancellationToken cancellation)
    {
        var expression = $$"""
            (async () => {
              if (!{{JsonSerializer.Serialize(site.CloudOrigins)}}.includes(location.origin)) return null;
              try { {{body}} } catch (_) { return null; }
            })()
            """;
        var args = JsonSerializer.Serialize(new { expression, awaitPromise = true, returnByValue = true });
        var json = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", args)
            .WaitAsync(TimeSpan.FromSeconds(10), cancellation);
        using var reply = JsonDocument.Parse(json);
        return reply.RootElement.TryGetProperty("result", out var result) &&
               result.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Object
            ? value.Clone() : null;
    }

    internal static bool Id(string? value) => value is { Length: > 0 and <= 24 } &&
        value.All(char.IsAsciiDigit);

    private static bool Successful(JsonElement data) =>
        Field(data, "state") is "true" or "1";

    internal static string? Field(JsonElement data, string name) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null,
        } : null;
}
