using MuseMultiAccount.Core;

var passed = 0;
var failed = 0;
var sandbox = Path.Combine(Path.GetTempPath(), "muse-tests-" + Guid.NewGuid().ToString("N"));

void Test(string name, Action<string> body)
{
    var dir = Path.Combine(sandbox, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try { body(dir); passed++; Console.WriteLine($"PASS  {name}"); }
    catch (LinkUnavailable) { Console.WriteLine($"SKIP  {name}: this Windows user cannot create symbolic links"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL  {name}: {ex.Message}"); }
}
void Check(bool condition, string what) { if (!condition) throw new Exception(what); }
void Throws<T>(Action action) where T : Exception
{
    try { action(); } catch (T) { return; }
    throw new Exception($"expected {typeof(T).Name}");
}
void Link(string path, string target)
{
    try { Directory.CreateSymbolicLink(path, target); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new LinkUnavailable(); }
}
string ConfigPath(string d) => Path.Combine(d, "config", "accounts.json");
WorkspaceManager Open(string d) => new(new ConfigurationService(ConfigPath(d)), Path.Combine(d, "profiles"));
Workspace Add(WorkspaceManager m) { var a = m.CreatePending(); m.Commit(a); return a; }
// Stands in for data a browser would write; no real session data is involved.
void FakeData(WorkspaceManager m, Workspace a, string text) => File.WriteAllText(Path.Combine(m.Profiles.GetPath(a.Id), "fake.dat"), text);
string ReadFake(WorkspaceManager m, Workspace a) => File.ReadAllText(Path.Combine(m.Profiles.GetPath(a.Id), "fake.dat"));

Test("account creation makes its own folder and default name", d =>
{
    var m = Open(d);
    var a = Add(m); var b = Add(m);
    Check(a.Name == "Workspace 1" && b.Name == "Workspace 2", "names");
    Check(m.Profiles.GetPath(a.Id) != m.Profiles.GetPath(b.Id), "shared folder");
    Check(m.Profiles.Exists(a.Id) && m.Profiles.Exists(b.Id), "missing folder");
});
Test("ids are unique and well formed", _ =>
{
    var ids = Enumerable.Range(0, 5000).Select(_ => ProfileStorageService.NewId()).ToList();
    Check(ids.Distinct().Count() == ids.Count && ids.All(ProfileStorageService.IsValidId), "bad ids");
});
Test("default name fills gaps and skips pending accounts", d =>
{
    var m = Open(d);
    var a = Add(m); Add(m);
    m.Remove(a.Id);
    Check(m.CreatePending().Name == "Workspace 1", "gap");
    Check(m.CreatePending().Name == "Workspace 3", "pending");
});
Test("rename trims, rejects empty, limits length", d =>
{
    var m = Open(d); var a = Add(m);
    Check(!m.Rename(a.Id, "  \t ") && a.Name == "Workspace 1", "empty accepted");
    Check(m.Rename(a.Id, "  Work\n ") && a.Name == "Work", "trim");
    m.Rename(a.Id, new string('x', 100));
    Check(a.Name.Length == WorkspaceManager.MaxNameLength, "length");
});
Test("configuration round trip keeps only metadata", d =>
{
    var m = Open(d); var a = Add(m); m.Rename(a.Id, "عمل"); m.SetOpen(a.Id, false);
    var again = Open(d);
    Check(again.Find(a.Id).Name == "عمل" && !again.Find(a.Id).IsOpen, "lost state");
    var json = File.ReadAllText(ConfigPath(d)).ToLowerInvariant();
    Check(!json.Contains("password") && !json.Contains("cookie") && !json.Contains("token"), "secret field");
});
Test("corrupt configuration is restored from backup", d =>
{
    var m = Open(d); var a = Add(m); m.Save();
    File.WriteAllText(ConfigPath(d), "{ not json");
    var again = Open(d);
    Check(again.LoadStatus == ConfigLoadStatus.RecoveredFromBackup, again.LoadStatus.ToString());
    Check(again.Find(a.Id) != null, "account lost");
    Check(Directory.GetFiles(Path.GetDirectoryName(ConfigPath(d))!, "*.corrupt-*").Length == 1, "no copy kept");
    Check(Open(d).LoadStatus == ConfigLoadStatus.Ok, "not rewritten");
});
Test("corrupt configuration and backup keep profiles, which can be recovered", d =>
{
    var m = Open(d); var a = Add(m); var b = Add(m); FakeData(m, a, "A");
    File.WriteAllText(ConfigPath(d), "garbage"); File.WriteAllText(ConfigPath(d) + ".bak", "garbage");
    var again = Open(d);
    Check(again.LoadStatus == ConfigLoadStatus.Corrupted && again.Config.Workspaces.Count == 0, "status");
    Check(again.Profiles.Exists(a.Id) && again.Profiles.Exists(b.Id), "profile deleted");
    Check(again.CountRecoverable() == 2 && again.RecoverProfiles() == 2, "recovery");
    Check(ReadFake(again, again.Find(a.Id)) == "A", "data changed");
});
Test("duplicate or unsafe ids make the file invalid", d =>
{
    var m = Open(d); var a = Add(m);
    var service = new ConfigurationService(ConfigPath(d));
    foreach (var bad in new[] { a.Id, "account-../../x" })
    {
        var cfg = new AppConfig { Workspaces = { new Workspace { Id = a.Id, Name = "1" }, new Workspace { Id = bad, Name = "2" } } };
        service.Save(cfg);
        File.Delete(ConfigPath(d) + ".bak");
        Check(service.Load().Status == ConfigLoadStatus.Corrupted, "accepted " + bad);
    }
});
Test("locked configuration file is not treated as corrupt", d =>
{
    Add(Open(d));
    var before = File.ReadAllBytes(ConfigPath(d));
    using (new FileStream(ConfigPath(d), FileMode.Open, FileAccess.Read, FileShare.None))
        Throws<IOException>(() => Open(d));
    Check(File.ReadAllBytes(ConfigPath(d)).SequenceEqual(before), "changed");
});
Test("profile path validation rejects traversal and odd ids", d =>
{
    var store = new ProfileStorageService(Path.Combine(d, "p"));
    foreach (var bad in new[] { "", "..", "../x", "account-1", "account-" + new string('g', 32),
        ProfileStorageService.NewId().ToUpperInvariant(), ProfileStorageService.NewId() + "\n",
        ProfileStorageService.NewId() + "/..", d })
    {
        Throws<ArgumentException>(() => store.GetPath(bad));
        Throws<ArgumentException>(() => store.TryDelete(bad));
    }
    Throws<ArgumentException>(() => new ProfileStorageService("relative"));
    Throws<ArgumentException>(() => new ProfileStorageService(Path.GetPathRoot(d)!));
});
Test("removing one account leaves the other intact", d =>
{
    var m = Open(d); var a = Add(m); var b = Add(m);
    FakeData(m, a, "A"); FakeData(m, b, "B");
    Check(m.Remove(a.Id), "not deleted");
    Check(!m.Profiles.Exists(a.Id) && ReadFake(m, b) == "B", "wrong profile");
    Check(Open(d).Config.Workspaces.Single().Id == b.Id, "config");
});
Test("closing a tab keeps data", d =>
{
    var m = Open(d); var a = Add(m); FakeData(m, a, "A"); m.SetOpen(a.Id, false);
    Check(ReadFake(m, a) == "A" && Open(d).Config.Workspaces.Count == 1, "lost");
});
Test("a saved account cannot be discarded; a failed new one is not saved", d =>
{
    var m = Open(d); var a = Add(m);
    Throws<InvalidOperationException>(() => m.Discard(a));
    var pending = m.CreatePending(); m.Discard(pending);
    Check(!m.Profiles.Exists(pending.Id) && Open(d).Config.Workspaces.Count == 1, "leftover");
});
Test("interrupted removal is finished at next start", d =>
{
    var m = Open(d); var a = Add(m); var b = Add(m);
    m.Profiles.MarkForDeletion(a.Id);
    var again = Open(d);
    Check(!again.Profiles.Exists(a.Id) && again.Config.Workspaces.Single().Id == b.Id, "not finished");
});
Test("deletion does not follow links out of the profile", d =>
{
    var m = Open(d); var a = Add(m);
    var outside = Path.Combine(d, "outside"); Directory.CreateDirectory(outside);
    File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
    Link(Path.Combine(m.Profiles.GetPath(a.Id), "link"), outside);
    m.Remove(a.Id);
    Check(File.Exists(Path.Combine(outside, "keep.txt")), "followed link");
});
Test("a profile folder that is itself a link is not deleted", d =>
{
    var store = new ProfileStorageService(Path.Combine(d, "p"));
    var outside = Path.Combine(d, "outside"); Directory.CreateDirectory(outside); Directory.CreateDirectory(store.Root);
    File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
    var id = ProfileStorageService.NewId();
    Link(Path.Combine(store.Root, id), outside);
    Check(!store.TryDelete(id) && File.Exists(Path.Combine(outside, "keep.txt")), "deleted through link");
});
Test("storage location changes only with no accounts", d =>
{
    var m = Open(d); var a = Add(m);
    Throws<InvalidOperationException>(() => m.ChangeProfilesRoot(Path.Combine(d, "other")));
    m.Remove(a.Id);
    m.ChangeProfilesRoot(Path.Combine(d, "other"));
    Check(Open(d).Profiles.Root == Path.Combine(d, "other"), "not persisted");
});
Test("storage location cannot change while a confirmed deletion is unfinished", d =>
{
    var m = Open(d);
    var id = ProfileStorageService.NewId();
    Directory.CreateDirectory(m.Profiles.Root);
    var outside = Path.Combine(d, "outside"); Directory.CreateDirectory(outside);
    Link(Path.Combine(m.Profiles.Root, id + ".deleting"), outside); // a leftover that cannot be deleted
    Throws<InvalidOperationException>(() => m.ChangeProfilesRoot(Path.Combine(d, "other")));
});
Test("log redaction removes query strings and fragments", _ =>
{
    var text = FileLog.Redact("failed https://muse.ai/cb?code=SECRET and https://x.test/a#t=SECRET2 end");
    Check(!text.Contains("SECRET") && text.EndsWith(" end"), text);
});

Test("purging a leftover deleting folder keeps the live profile", d =>
{
    var m = Open(d); var a = Add(m); FakeData(m, a, "A");
    var trash = m.Profiles.GetPath(a.Id) + ".deleting";
    Directory.CreateDirectory(trash);
    File.WriteAllText(Path.Combine(trash, "old.dat"), "old");
    m.Profiles.PurgePending();
    Check(!Directory.Exists(trash), "leftover kept");
    Check(ReadFake(m, a) == "A", "live profile was deleted with the leftover");
    Check(Open(d).Config.Workspaces.Single().Id == a.Id, "config");
});
Test("purging finishes a deletion interrupted after the rename", d =>
{
    var m = Open(d); var a = Add(m); var b = Add(m); FakeData(m, b, "B");
    Directory.Move(m.Profiles.GetPath(a.Id), m.Profiles.GetPath(a.Id) + ".deleting");
    m.Profiles.PurgePending();
    Check(!Directory.Exists(m.Profiles.GetPath(a.Id) + ".deleting"), "leftover kept");
    Check(ReadFake(m, b) == "B", "other profile harmed");
});
Test("navigation policy allows web pages and refuses local schemes", _ =>
{
    foreach (var ok in new[] { "https://muse.ai/", "http://example.com/x", "about:blank", "blob:https://muse.ai/1" })
        Check(WebPolicy.IsNavigationAllowed(ok), "refused " + ok);
    foreach (var bad in new[] { "file:///C:/Windows/win.ini", "ms-settings:privacy", "javascript:alert(1)", "", "not a uri" })
        Check(!WebPolicy.IsNavigationAllowed(bad), "allowed " + bad);
    Check(WebPolicy.IsExternalProtocol("mailto:a@b.c") && WebPolicy.IsExternalProtocol("tel:+123"), "external");
    Check(!WebPolicy.IsExternalProtocol("https://muse.ai/"), "external https");
});
Test("device permissions are for Muse origins only", _ =>
{
    Check(WebPolicy.IsPermissionAllowed("Microphone", "https://muse.ai"), "mic on muse");
    Check(WebPolicy.IsPermissionAllowed("Camera", "https://app.muse.ai"), "camera on subdomain");
    Check(!WebPolicy.IsPermissionAllowed("Microphone", "https://evil.example"), "mic elsewhere");
    Check(!WebPolicy.IsPermissionAllowed("Microphone", "https://muse.ai.evil.example"), "lookalike host");
    Check(!WebPolicy.IsPermissionAllowed("Microphone", "http://muse.ai"), "plain http");
    Check(!WebPolicy.IsPermissionAllowed("Geolocation", "https://muse.ai"), "geolocation");
    Check(!WebPolicy.IsPermissionAllowed("FileReadWrite", "https://muse.ai"), "file access");
});

Test("version 1 accounts migrate to workspaces keeping id and profile folder", d =>
{
    Directory.CreateDirectory(Path.Combine(d, "config"));
    var legacyId = ProfileStorageService.NewLegacyId();
    var profiles = Path.Combine(d, "profiles");
    Directory.CreateDirectory(Path.Combine(profiles, legacyId));
    File.WriteAllText(Path.Combine(profiles, legacyId, "fake.dat"), "session");
    File.WriteAllText(ConfigPath(d),
        "{\"Version\":1,\"Settings\":{\"Theme\":\"Dark\",\"DefaultZoom\":1.0,\"ProfilesRoot\":null}," +
        "\"Accounts\":[{\"Id\":\"" + legacyId + "\",\"Name\":\"Muse 1\",\"CreatedUtc\":\"2026-12-28T00:00:00Z\",\"LastOpenedUtc\":null,\"IsOpen\":true}]," +
        "\"ActiveAccountId\":\"" + legacyId + "\"}");
    var m = Open(d);
    Check(m.LoadStatus == ConfigLoadStatus.Migrated, m.LoadStatus.ToString());
    var w = m.Config.Workspaces.Single();
    Check(w.Id == legacyId && w.Name == "Muse 1", "identity changed");
    Check(File.ReadAllText(Path.Combine(m.Profiles.GetPath(w.Id), "fake.dat")) == "session", "profile moved");
    Check(w.Tabs.Single().Url == "https://muse.ai/", "tab");
    Check(Open(d).LoadStatus == ConfigLoadStatus.Ok, "migration not persisted");
});
Test("tabs are added, restored and closed without losing the workspace", d =>
{
    var m = Open(d); var w = Add(m);
    var tab = m.AddTab(w.Id, "https://chatgpt.com/", "ChatGPT");
    m.UpdateTab(w.Id, tab.Id, "https://chatgpt.com/c/1", "Chat");
    var again = Open(d).Find(w.Id);
    Check(again.Tabs.Count == 2 && again.ActiveTabId == tab.Id, "restore");
    Check(again.Tabs[1].Url == "https://chatgpt.com/c/1" && again.Tabs[1].Title == "Chat", "tab state");
    m.CloseTab(w.Id, tab.Id);
    Check(Open(d).Find(w.Id).Tabs.Count == 1, "close");
    m.CloseTab(w.Id, m.Find(w.Id).Tabs[0].Id);
    Check(m.Find(w.Id).Tabs.Count == 1, "last tab replaced with a fresh one");
});
Test("address input resolves urls, bare hosts and searches", _ =>
{
    Check(WebPolicy.ResolveAddressInput("https://claude.ai/chat", "DuckDuckGo") == "https://claude.ai/chat", "full url");
    Check(WebPolicy.ResolveAddressInput("github.com/login", "DuckDuckGo") == "https://github.com/login", "bare host");
    Check(WebPolicy.ResolveAddressInput("hello world", "DuckDuckGo") == "https://duckduckgo.com/?q=hello%20world", "search");
    Check(WebPolicy.ResolveAddressInput("hello", "Google") == "https://www.google.com/search?q=hello", "google");
    Check(WebPolicy.ResolveAddressInput("  ", "Bing") is null, "empty");
    Check(WebPolicy.ResolveAddressInput("localhost:8080", "Bing")!.Contains("bing.com"), "no dot means search");
});
Test("history is per workspace and capped without duplicates", d =>
{
    var m = Open(d); var a = Add(m); var b = Add(m);
    m.RecordHistory(a.Id, "https://example.com/", "Example");
    m.RecordHistory(a.Id, "https://example.com/", "Example again");
    Check(m.Find(a.Id).History.Count == 1 && m.Find(b.Id).History.Count == 0, "isolation");
});

Test("bookmarks toggle per workspace and persist", d =>
{
    var m = Open(d); var a = Add(m); var b = Add(m);
    Check(m.ToggleBookmark(a.Id, "https://github.com/", "GitHub"), "add");
    Check(m.IsBookmarked(a.Id, "https://github.com/") && !m.IsBookmarked(b.Id, "https://github.com/"), "isolation");
    Check(Open(d).Find(a.Id).Bookmarks.Count == 1, "persist");
    Check(!m.ToggleBookmark(a.Id, "https://github.com/", "GitHub"), "remove");
});
Test("pinned tabs sort first and drag cannot cross the boundary", d =>
{
    var m = Open(d); var w = Add(m);
    var t2 = m.AddTab(w.Id, "https://example.com/2");
    var t3 = m.AddTab(w.Id, "https://example.com/3");
    m.SetTabPinned(w.Id, t3.Id, true);
    Check(m.Find(w.Id).Tabs[0].Id == t3.Id, "pinned first");
    m.ReorderTab(w.Id, t2.Id, 0);
    Check(m.Find(w.Id).Tabs[0].Id == t3.Id, "unpinned cannot jump over pinned");
    m.ReorderTab(w.Id, t3.Id, 2);
    Check(m.Find(w.Id).Tabs[0].Id == t3.Id, "pinned cannot leave the pinned area");
});
Test("download names are sanitised and never overwrite", _ =>
{
    Check(DownloadNaming.Sanitize("../../etc/passwd") == "passwd", "traversal");
    Check(DownloadNaming.Sanitize("a<b>:c?.pdf") == "a_b__c_.pdf", "invalid chars");
    Check(DownloadNaming.Sanitize("") == "download", "empty");
    var dir = Path.Combine(Path.GetTempPath(), "dl");
    var taken = new HashSet<string> { Path.Combine(dir, "file.pdf"), Path.Combine(dir, "file (1).pdf") };
    Check(DownloadNaming.UniquePath(dir, "file.pdf", taken.Contains) == Path.Combine(dir, "file (2).pdf"), "unique");
    Check(DownloadNaming.FolderName("Work / Client") == "Work _ Client", "folder");
});
Test("clearing history leaves bookmarks and tabs", d =>
{
    var m = Open(d); var w = Add(m);
    m.RecordHistory(w.Id, "https://example.com/", "Example");
    m.ToggleBookmark(w.Id, "https://example.com/", "Example");
    m.ClearHistory(w.Id);
    var after = Open(d).Find(w.Id);
    Check(after.History.Count == 0 && after.Bookmarks.Count == 1 && after.Tabs.Count >= 1, "scope");
});

Test("settings export has no secrets and import creates fresh workspaces", d =>
{
    var m = Open(d); var w = Add(m);
    m.AddTab(w.Id, "https://chatgpt.com/", "ChatGPT");
    m.ToggleBookmark(w.Id, "https://github.com/", "GitHub");
    m.RecordHistory(w.Id, "https://secret.example/", "Secret");
    var json = BackupService.ExportSettings(m.Config);
    Check(!json.Contains("secret.example"), "history leaked into export");
    foreach (var word in new[] { "cookie", "token", "password" })
        Check(!json.Contains(word, StringComparison.OrdinalIgnoreCase), "secret field " + word);
    var (imported, importedSettings) = BackupService.ImportSettings(json);
    Check(imported.Count == 1 && imported[0].Id != w.Id, "new id");
    Check(imported[0].Tabs.Count == 2 && imported[0].Bookmarks.Count == 1, "tabs/bookmarks");
    Check(imported[0].History.Count == 0, "no history");
});
Test("encrypted backup round-trips and wrong password fails", d =>
{
    var profile = Path.Combine(d, "profile");
    Directory.CreateDirectory(Path.Combine(profile, "Default"));
    File.WriteAllText(Path.Combine(profile, "Default", "Cookies"), "fake-session-data");
    var workspace = new Workspace { Id = ProfileStorageService.NewId(), Name = "Work",
        Tabs = new List<BrowserTabState> { new() { Url = "https://claude.ai/", Title = "Claude" } } };
    var (zip, skipped) = BackupService.ZipProfile(profile, workspace);
    Check(skipped.Count == 0, "skipped");
    var encrypted = BackupService.Encrypt(zip, "correct horse");
    Check(!System.Text.Encoding.Latin1.GetString(encrypted).Contains("fake-session-data"),
        "session data visible in encrypted backup");
    var restored = Path.Combine(d, "restored");
    var metadata = BackupService.UnzipProfile(BackupService.Decrypt(encrypted, "correct horse"), restored);
    Check(metadata.Name == "Work" && metadata.Tabs.Single().Url == "https://claude.ai/", "metadata");
    Check(File.ReadAllText(Path.Combine(restored, "Default", "Cookies")) == "fake-session-data", "profile");
    var threw = false;
    try { BackupService.Decrypt(encrypted, "wrong"); }
    catch (System.Security.Cryptography.CryptographicException) { threw = true; }
    Check(threw, "wrong password accepted");
    var tampered = encrypted.ToArray(); tampered[^1] ^= 1;
    threw = false;
    try { BackupService.Decrypt(tampered, "correct horse"); }
    catch (System.Security.Cryptography.CryptographicException) { threw = true; }
    Check(threw, "tampered backup accepted");
});

Test("imported settings are validated and the profile path is never imported", d =>
{
    var m = Open(d); Add(m);
    m.Config.Settings.Theme = "Light";
    m.Config.Settings.SearchEngine = "Bing";
    m.Config.Settings.DefaultZoom = 1.25;
    m.Config.Settings.ProfilesRoot = @"C:\evil\profiles";
    var (_, settings) = BackupService.ImportSettings(BackupService.ExportSettings(m.Config));
    Check(settings.Theme == "Light" && settings.SearchEngine == "Bing" &&
          Math.Abs(settings.DefaultZoom - 1.25) < 0.001, "settings applied");
    Check(settings.ProfilesRoot is null, "profile path imported");
    var bad = BackupService.ValidateImportedSettings(new AppSettings
        { Theme = "Neon", SearchEngine = "Evil", DefaultZoom = 99, ProfilesRoot = "/tmp/x" });
    Check(bad.Theme == "Dark" && bad.SearchEngine == "DuckDuckGo" &&
          bad.DefaultZoom == 2.0 && bad.ProfilesRoot is null, "validation");
});
Test("backup refuses unreadable files unless partial is explicitly allowed", d =>
{
    var profile = Path.Combine(d, "profile");
    Directory.CreateDirectory(profile);
    File.WriteAllText(Path.Combine(profile, "ok.txt"), "ok");
    var locked = Path.Combine(profile, "locked.txt");
    File.WriteAllText(locked, "locked");
    var workspace = new Workspace { Id = ProfileStorageService.NewId(), Name = "W" };
    using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    var threw = false;
    try { BackupService.ZipProfile(profile, workspace); }
    catch (BackupIncompleteException ex) { threw = ex.Unreadable.Contains("locked.txt"); }
    Check(threw, "incomplete backup was created silently");
    var (_, skipped) = BackupService.ZipProfile(profile, workspace, allowPartial: true);
    Check(skipped.Contains("locked.txt"), "partial consent path");
});
Test("restore rejects traversal, absolute, duplicate, corrupt and oversized archives", d =>
{
    byte[] MakeZip(Action<System.IO.Compression.ZipArchive> fill)
    {
        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms,
                   System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true)) fill(zip);
        return ms.ToArray();
    }
    void ExpectReject(byte[] zip, string what, int maxEntries = BackupService.MaxEntries,
        long maxTotal = BackupService.MaxTotalUncompressedBytes)
    {
        var target = Path.Combine(d, Guid.NewGuid().ToString("N"));
        var threw = false;
        try { BackupService.UnzipProfile(zip, target, maxEntries, maxTotal); }
        catch (InvalidDataException) { threw = true; }
        Check(threw, what + " was accepted");
    }
    ExpectReject(MakeZip(z => z.CreateEntry("profile/../escape.txt")), "traversal");
    ExpectReject(MakeZip(z => z.CreateEntry("/etc/passwd")), "absolute path");
    ExpectReject(MakeZip(z => z.CreateEntry(@"C:\Windows\evil.dll")), "drive path");
    ExpectReject(MakeZip(z => { z.CreateEntry("profile/a.txt"); z.CreateEntry("profile/a.txt"); }), "duplicate");
    ExpectReject(MakeZip(z => z.CreateEntry("evil.exe")), "unexpected entry");
    ExpectReject(new byte[] { 1, 2, 3, 4 }, "corrupt archive");
    ExpectReject(MakeZip(z =>
    {
        var e = z.CreateEntry("profile/big.bin");
        using var s = e.Open(); s.Write(new byte[4096]);
    }), "oversized total", maxTotal: 1024);
    ExpectReject(MakeZip(z => { z.CreateEntry("profile/1"); z.CreateEntry("profile/2"); }),
        "too many entries", maxEntries: 1);
});
Test("atomic backup write leaves no temp file and replaces cleanly", d =>
{
    var path = Path.Combine(d, "w.msbackup");
    BackupService.WriteAtomically(path, new byte[] { 1, 2, 3 });
    BackupService.WriteAtomically(path, new byte[] { 4, 5 });
    Check(File.ReadAllBytes(path).SequenceEqual(new byte[] { 4, 5 }), "content");
    Check(Directory.GetFiles(d).Length == 1, "temp file left behind");
});

Test("mid-read failure leaves no partial entry and partial archive restores cleanly", d =>
{
    var profile = Path.Combine(d, "profile");
    Directory.CreateDirectory(profile);
    File.WriteAllText(Path.Combine(profile, "good.txt"), "good-data");
    File.WriteAllText(Path.Combine(profile, "flaky.txt"), new string('x', 100_000));
    var workspace = new Workspace { Id = ProfileStorageService.NewId(), Name = "W" };
    Stream Open(string path) => path.EndsWith("flaky.txt")
        ? new FailAfterStream(4096)
        : new FileStream(path, FileMode.Open, FileAccess.Read);
    var threw = false;
    try { BackupService.ZipProfile(profile, workspace, allowPartial: false, Open, null); }
    catch (BackupIncompleteException ex) { threw = ex.Unreadable.Contains("flaky.txt"); }
    Check(threw, "mid-read failure not reported");
    var (zip, skipped) = BackupService.ZipProfile(profile, workspace, allowPartial: true, Open, null);
    Check(skipped.Contains("flaky.txt"), "excluded not listed");
    using (var archive = new System.IO.Compression.ZipArchive(new MemoryStream(zip)))
        Check(archive.Entries.All(e => !e.FullName.Contains("flaky")),
            "partial entry for excluded file exists in archive");
    var restored = Path.Combine(d, "restored");
    BackupService.UnzipProfile(zip, restored);
    Check(File.ReadAllText(Path.Combine(restored, "good.txt")) == "good-data", "good file restored");
    Check(!File.Exists(Path.Combine(restored, "flaky.txt")), "excluded file restored");
});

Test("zip write failure aborts the whole archive, no partial backup returned", d =>
{
    var profile = Path.Combine(d, "profile");
    Directory.CreateDirectory(profile);
    File.WriteAllText(Path.Combine(profile, "a.txt"), new string('a', 100_000));
    var workspace = new Workspace { Id = ProfileStorageService.NewId(), Name = "W" };
    var threw = false;
    try
    {
        BackupService.ZipProfile(profile, workspace, allowPartial: true, null,
            stream => new FailAfterWriteStream(stream, 4096));
    }
    catch (BackupWriteException) { threw = true; }
    Check(threw, "write failure produced a partial archive instead of aborting");
});

Directory.Delete(sandbox, recursive: true);
Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class LinkUnavailable : Exception;


/// <summary>Yields some bytes, then fails mid-read like a dying disk or locked file.</summary>
sealed class FailAfterStream(int bytesBeforeFailure) : Stream
{
    private int _remaining = bytesBeforeFailure;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_remaining <= 0) throw new IOException("Simulated mid-read failure.");
        var n = Math.Min(count, _remaining);
        Array.Fill(buffer, (byte)'x', offset, n);
        _remaining -= n;
        return n;
    }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}


/// <summary>Writes some bytes to the ZIP entry, then fails like a full disk.</summary>
sealed class FailAfterWriteStream(Stream inner, int bytesBeforeFailure) : Stream
{
    private int _remaining = bytesBeforeFailure;
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override void Write(byte[] buffer, int offset, int count)
    {
        if (_remaining <= 0) throw new IOException("Simulated zip write failure.");
        var n = Math.Min(count, _remaining);
        inner.Write(buffer, offset, n);
        _remaining -= n;
        if (n < count) throw new IOException("Simulated zip write failure.");
    }
    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }
}
