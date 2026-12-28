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
AccountManager Open(string d) => new(new ConfigurationService(ConfigPath(d)), Path.Combine(d, "profiles"));
MuseAccount Add(AccountManager m) { var a = m.CreatePending(); m.Commit(a); return a; }
// Stands in for data a browser would write; no real session data is involved.
void FakeData(AccountManager m, MuseAccount a, string text) => File.WriteAllText(Path.Combine(m.Profiles.GetPath(a.Id), "fake.dat"), text);
string ReadFake(AccountManager m, MuseAccount a) => File.ReadAllText(Path.Combine(m.Profiles.GetPath(a.Id), "fake.dat"));

Test("account creation makes its own folder and default name", d =>
{
    var m = Open(d);
    var a = Add(m); var b = Add(m);
    Check(a.Name == "Muse 1" && b.Name == "Muse 2", "names");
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
    Check(m.CreatePending().Name == "Muse 1", "gap");
    Check(m.CreatePending().Name == "Muse 3", "pending");
});
Test("rename trims, rejects empty, limits length", d =>
{
    var m = Open(d); var a = Add(m);
    Check(!m.Rename(a.Id, "  \t ") && a.Name == "Muse 1", "empty accepted");
    Check(m.Rename(a.Id, "  Work\n ") && a.Name == "Work", "trim");
    m.Rename(a.Id, new string('x', 100));
    Check(a.Name.Length == AccountManager.MaxNameLength, "length");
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
    Check(again.LoadStatus == ConfigLoadStatus.Corrupted && again.Config.Accounts.Count == 0, "status");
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
        var cfg = new AppConfig { Accounts = { new MuseAccount { Id = a.Id, Name = "1" }, new MuseAccount { Id = bad, Name = "2" } } };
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
    Check(Open(d).Config.Accounts.Single().Id == b.Id, "config");
});
Test("closing a tab keeps data", d =>
{
    var m = Open(d); var a = Add(m); FakeData(m, a, "A"); m.SetOpen(a.Id, false);
    Check(ReadFake(m, a) == "A" && Open(d).Config.Accounts.Count == 1, "lost");
});
Test("a saved account cannot be discarded; a failed new one is not saved", d =>
{
    var m = Open(d); var a = Add(m);
    Throws<InvalidOperationException>(() => m.Discard(a));
    var pending = m.CreatePending(); m.Discard(pending);
    Check(!m.Profiles.Exists(pending.Id) && Open(d).Config.Accounts.Count == 1, "leftover");
});
Test("interrupted removal is finished at next start", d =>
{
    var m = Open(d); var a = Add(m); var b = Add(m);
    m.Profiles.MarkForDeletion(a.Id);
    var again = Open(d);
    Check(!again.Profiles.Exists(a.Id) && again.Config.Accounts.Single().Id == b.Id, "not finished");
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
    Check(Open(d).Config.Accounts.Single().Id == a.Id, "config");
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

Directory.Delete(sandbox, recursive: true);
Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

sealed class LinkUnavailable : Exception;
