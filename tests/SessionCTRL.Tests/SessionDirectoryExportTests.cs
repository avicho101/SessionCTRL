using System.Text;
using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Infrastructure.Services;
using SessionCTRL.Infrastructure.Ssh;
using SessionCTRL.Infrastructure.Storage;

namespace SessionCTRL.Tests;

/// <summary>
/// Validation for the sidebar "Export all sessions &amp; folders" flow: the whole sessions directory travels in one file,
/// the folder hierarchy (parents, sub-folders, duplicate names in different branches, folder defaults and the folder each
/// session lives in) is kept on the other PC, and credentials are either left out or included encrypted.
/// </summary>
public sealed class SessionDirectoryExportTests
{
    private const string Password = "S3cr3t-Pa55w0rd-Unique-4711";
    private const string Passphrase = "directory export passphrase 2026";

    private sealed record Tree(Folder Company, Folder Dc1, Folder Linux, Folder Windows, Folder Branch, Folder Eu, Folder Us, Folder EuProd, Folder UsProd,
        Session Deploy, Session Build, Session WinApp, Session Bastion, Session Template, CredentialProfile Admin, CredentialProfile DeployCred, SshKeyEntry Key);

    private static Tree Populate(TestEnv env)
    {
        var company = new Folder { Name = "Company", SortOrder = 1, Notes = "Root of the company tree" };
        env.Store.SaveFolder(company);
        var dc1 = new Folder { Name = "Datacenter 1", ParentId = company.Id, SortOrder = 0 };
        env.Store.SaveFolder(dc1);
        var linux = new Folder { Name = "Linux Servers", ParentId = dc1.Id, SortOrder = 0 };
        env.Store.SaveFolder(linux);
        var windows = new Folder { Name = "Windows Servers", ParentId = dc1.Id, SortOrder = 1 };
        env.Store.SaveFolder(windows);
        var branch = new Folder { Name = "Branch Office", SortOrder = 2 };
        env.Store.SaveFolder(branch);
        // Two different branches that both contain a folder named "Production": the import must not merge them.
        var eu = new Folder { Name = "EU", ParentId = company.Id, SortOrder = 5 };
        env.Store.SaveFolder(eu);
        var us = new Folder { Name = "US", ParentId = company.Id, SortOrder = 6 };
        env.Store.SaveFolder(us);
        var euProd = new Folder { Name = "Production", ParentId = eu.Id, SortOrder = 0 };
        env.Store.SaveFolder(euProd);
        var usProd = new Folder { Name = "Production", ParentId = us.Id, SortOrder = 0 };
        env.Store.SaveFolder(usProd);

        var key = env.Credentials.GenerateKey("deploy-key", KeyAlgorithmChoice.Ed25519);
        var deployCred = env.Credentials.Save(new CredentialProfile { Name = "deploy", Kind = CredentialKind.PrivateKey, Username = "deploy", KeyId = key.Id }, null);
        var admin = env.Credentials.Save(new CredentialProfile { Name = "admin", Kind = CredentialKind.Password, Username = "admin", Domain = "CORP" }, Password);
        linux.Defaults.CredentialId = admin.Id; // folder defaults inherit down to session "deploy-01"
        env.Store.SaveFolder(linux);

        var deploy = new Session { Name = "deploy-01", Host = "deploy01.corp.example", FolderId = linux.Id, Tags = { "prod", "linux" }, Notes = "Deploy host", IsFavorite = true };
        deploy.Settings.Username = "deploy";
        deploy.Port = 2222;
        deploy.Settings.CredentialId = deployCred.Id;
        var build = new Session { Name = "build-02", Host = "build02.corp.example", FolderId = linux.Id, Protocol = ConnectionProtocol.Ssh };
        build.Settings.JumpHostSessionId = deploy.Id;
        build.Settings.GatewayCredentialId = admin.Id;
        var winApp = new Session { Name = "app-03", Host = "10.20.30.40", FolderId = windows.Id, Protocol = ConnectionProtocol.Sftp };
        winApp.Settings.Username = "svc_app";
        winApp.Settings.CredentialId = admin.Id;
        var bastion = new Session { Name = "bastion", Host = "bastion.example.com" }; // no folder: lives at the library root
        bastion.Settings.Username = "ops";
        bastion.Port = 2200;
        var template = new Session { Name = "Linux template", Host = "template.example.com", Protocol = ConnectionProtocol.Ssh, IsTemplate = true };
        env.Store.SaveSessions(new[] { deploy, build, winApp, bastion, template });
        env.Store.SaveSnippet(new Snippet { Name = "disk", Body = "df -h" });
        return new Tree(company, dc1, linux, windows, branch, eu, us, euProd, usProd, deploy, build, winApp, bastion, template, admin, deployCred, env.Store.GetKey(key.Id)!);
    }

    /// <summary>Builds "Company/Datacenter 1/Linux Servers" style paths for every folder, keyed by folder id.</summary>
    private static Dictionary<Guid, string> FolderPathMap(DataStore store)
    {
        var byId = store.Folders.ToDictionary(f => f.Id);
        string PathOf(Folder f) => f.ParentId is { } p && byId.TryGetValue(p, out var parent) ? PathOf(parent) + "/" + f.Name : f.Name;
        return store.Folders.ToDictionary(f => f.Id, PathOf);
    }

    private static Dictionary<string, string> SessionFolderPaths(DataStore store)
    {
        var paths = FolderPathMap(store);
        return store.Sessions.Concat(store.Templates).ToDictionary(s => s.Name, s => s.FolderId is { } f && paths.TryGetValue(f, out var p) ? p : "");
    }

    private static readonly string[] ExpectedFolderPaths =
    {
        "Company",
        "Company/Datacenter 1",
        "Company/Datacenter 1/Linux Servers",
        "Company/Datacenter 1/Windows Servers",
        "Company/EU",
        "Company/EU/Production",
        "Company/US",
        "Company/US/Production",
        "Branch Office",
    };

    private static void AssertHierarchyAndSettingsMatch(TestEnv source, TestEnv target, Tree tree)
    {
        var srcMap = FolderPathMap(source.Store);
        var dstMap = FolderPathMap(target.Store);
        Assert.Equal(ExpectedFolderPaths.OrderBy(x => x), dstMap.Values.OrderBy(x => x));
        // Every source folder exists at the same path on the other PC, under a fresh id.
        foreach (var (id, path) in srcMap)
        {
            var imported = target.Store.Folders.Single(f => dstMap[f.Id] == path);
            Assert.NotEqual(id, imported.Id);
        }
        // Roots stay roots, children stay under the same parent names.
        Assert.Null(target.Store.Folders.Single(f => f.Name == "Company").ParentId);
        Assert.Null(target.Store.Folders.Single(f => f.Name == "Branch Office").ParentId);
        var companyId = target.Store.Folders.Single(f => f.Name == "Company").Id;
        var dcId = target.Store.Folders.Single(f => f.Name == "Datacenter 1").Id;
        Assert.Equal(companyId, target.Store.Folders.Single(f => f.Name == "Datacenter 1").ParentId);
        var linux = target.Store.Folders.Single(f => f.Name == "Linux Servers");
        var windows = target.Store.Folders.Single(f => f.Name == "Windows Servers");
        Assert.Equal(dcId, linux.ParentId);
        Assert.Equal(dcId, windows.ParentId);
        // The two same-named "Production" folders remain in their own branches.
        var eu = target.Store.Folders.Single(f => f.Name == "EU");
        var us = target.Store.Folders.Single(f => f.Name == "US");
        var pros = target.Store.Folders.Where(f => f.Name == "Production").ToList();
        Assert.Equal(2, pros.Count);
        Assert.Contains(pros, p => p.ParentId == eu.Id);
        Assert.Contains(pros, p => p.ParentId == us.Id);
        // Folder metadata survives.
        var importedCompany = target.Store.Folders.Single(f => f.Name == "Company");
        Assert.Equal(tree.Company.Notes, importedCompany.Notes);
        Assert.Equal(tree.Company.SortOrder, importedCompany.SortOrder);
        Assert.Equal(2, target.Store.Folders.Single(f => f.Name == "Branch Office").SortOrder);

        // Sessions live in the same folders (by path), templates included, and root sessions stay at the root.
        Assert.Equal(SessionFolderPaths(source.Store), SessionFolderPaths(target.Store));
        Assert.Equal("Company/Datacenter 1/Linux Servers", SessionFolderPaths(target.Store)["deploy-01"]);
        Assert.Equal("Company/Datacenter 1/Linux Servers", SessionFolderPaths(target.Store)["build-02"]);
        Assert.Equal("Company/Datacenter 1/Windows Servers", SessionFolderPaths(target.Store)["app-03"]);
        Assert.Equal("", SessionFolderPaths(target.Store)["bastion"]);
        Assert.Equal("", SessionFolderPaths(target.Store)["Linux template"]);

        // Session settings and remapped references survive.
        var deploy = target.Store.Sessions.Single(s => s.Name == "deploy-01");
        Assert.Equal("deploy01.corp.example", deploy.Host);
        Assert.Equal(2222, deploy.Port);
        Assert.Equal("deploy", deploy.Settings.Username);
        Assert.True(deploy.IsFavorite);
        Assert.Equal("Deploy host", deploy.Notes);
        Assert.Equal(new[] { "linux", "prod" }, deploy.Tags.OrderBy(t => t).ToArray());
        var admin = target.Store.Credentials.Single(c => c.Name == "admin");
        var deployCred = target.Store.Credentials.Single(c => c.Name == "deploy");
        var build = target.Store.Sessions.Single(s => s.Name == "build-02");
        var app = target.Store.Sessions.Single(s => s.Name == "app-03");
        Assert.Equal(admin.Id, build.Settings.GatewayCredentialId);
        Assert.Equal(admin.Id, app.Settings.CredentialId);
        Assert.Equal(deploy.Id, build.Settings.JumpHostSessionId);
        // Folder defaults are remapped and still inherited by the session below the folder.
        Assert.Equal(admin.Id, linux.Defaults.CredentialId);
        Assert.Equal(deployCred.Id, target.Settings.Resolve(deploy).CredentialId); // session-level credential
        Assert.Equal(admin.Id, target.Settings.Resolve(build).CredentialId); // inherited from the remapped folder default
        Assert.NotNull(deployCred);
        Assert.Equal("CORP", admin.Domain);
        Assert.Equal(ConnectionProtocol.Sftp, app.Protocol);
        var template = target.Store.Templates.Single();
        Assert.Equal("Linux template", template.Name);
        Assert.Equal("disk", target.Store.Snippets.Single().Name);
    }

    [Fact]
    public void Export_all_without_credentials_keeps_the_folder_hierarchy_and_leaves_secrets_behind()
    {
        using var source = new TestEnv();
        var tree = Populate(source);
        var text = source.CreateImportExport().Export(new ExportOptions(null, null, IncludeSecrets: false, Passphrase: null));
        Assert.False(NativeFormat.IsEncrypted(text));
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain("PRIVATE KEY", text);

        // The file itself carries the parent/child relations: every folder references its exported parent's id.
        var doc = NativeFormat.Deserialize(text, null);
        Assert.Equal(9, doc.Folders.Count);
        Guid Id(string name) => doc.Folders.Single(f => f.Name == name).Id;
        Assert.Null(doc.Folders.Single(f => f.Name == "Company").ParentId);
        Assert.Null(doc.Folders.Single(f => f.Name == "Branch Office").ParentId);
        Assert.Equal(Id("Company"), doc.Folders.Single(f => f.Name == "Datacenter 1").ParentId);
        Assert.Equal(Id("Datacenter 1"), doc.Folders.Single(f => f.Name == "Linux Servers").ParentId);
        Assert.Equal(Id("Datacenter 1"), doc.Folders.Single(f => f.Name == "Windows Servers").ParentId);
        Assert.Equal(2, doc.Folders.Count(f => f.Name == "Production"));
        Assert.Contains(doc.Folders, f => f.Name == "Production" && f.ParentId == Id("EU"));
        Assert.Contains(doc.Folders, f => f.Name == "Production" && f.ParentId == Id("US"));
        Assert.Equal(4, doc.Sessions.Count(s => !s.IsTemplate)); // 4 sessions + 1 template
        Assert.Single(doc.Sessions, s => s.IsTemplate);
        Assert.Equal(doc.Folders.Single(f => f.Name == "Linux Servers").Id, doc.Sessions.Single(s => s.Name == "deploy-01").FolderId);
        Assert.Null(doc.Sessions.Single(s => s.Name == "bastion").FolderId);
        Assert.Null(doc.Secrets);
        Assert.All(doc.Credentials, c => Assert.Null(c.PasswordSecretId));
        Assert.All(doc.Keys, k => Assert.Equal(Guid.Empty, k.PrivateKeySecretId));
        Assert.Contains("\"folders\"", text);

        // Import on a brand-new PC (empty library): the tree, sessions and settings are recreated exactly.
        using var target = new TestEnv();
        var report = target.CreateImportExport().Import(doc, null);
        Assert.Equal(9, report.Folders);
        Assert.Equal(5, report.Sessions);
        Assert.Equal(2, report.Credentials);
        Assert.Equal(0, report.Keys);
        Assert.Contains(report.Warnings, w => w.Contains("admin") && w.Contains("no password"));
        Assert.Contains(report.Warnings, w => w.Contains("deploy-key") && w.Contains("private key"));
        Assert.Equal(0, target.Vault.Count); // no password or key material arrived
        Assert.Null(target.Store.Credentials.Single(c => c.Name == "admin").PasswordSecretId);
        Assert.Null(target.Store.Credentials.Single(c => c.Name == "deploy").KeyId);
        AssertHierarchyAndSettingsMatch(source, target, tree);
        Assert.Equal(1, target.Store.Snippets.Count);
    }

    [Fact]
    public void Export_all_with_credentials_is_encrypted_and_restores_hierarchy_passwords_and_keys()
    {
        using var source = new TestEnv();
        var tree = Populate(source);
        var svc = source.CreateImportExport();
        Assert.Throws<ArgumentException>(() => svc.Export(new ExportOptions(null, null, IncludeSecrets: true, Passphrase: null)));
        var text = svc.Export(new ExportOptions(null, null, IncludeSecrets: true, Passphrase: Passphrase));

        // The whole file is encrypted: no plaintext password, folder names or hosts are visible.
        Assert.True(NativeFormat.IsEncrypted(text));
        Assert.DoesNotContain(Password, text);
        Assert.DoesNotContain("Datacenter 1", text);
        Assert.DoesNotContain("deploy01.corp.example", text);
        Assert.Throws<ExportFormatException>(() => NativeFormat.Deserialize(text, null));
        Assert.Throws<ExportFormatException>(() => NativeFormat.Deserialize(text, "wrong passphrase that is long enough"));
        var doc = NativeFormat.Deserialize(text, Passphrase);

        using var target = new TestEnv();
        var report = target.CreateImportExport().Import(doc, null);
        Assert.Equal(9, report.Folders);
        Assert.Equal(5, report.Sessions);
        Assert.Equal(2, report.Credentials);
        Assert.Equal(1, report.Keys);
        Assert.Empty(report.Warnings);
        AssertHierarchyAndSettingsMatch(source, target, tree);

        // Credentials arrived with their secrets: saved password, SSH private key and the references to them.
        var admin = target.Store.Credentials.Single(c => c.Name == "admin");
        Assert.Equal(Password, target.Credentials.GetPassword(admin));
        Assert.NotEqual(tree.Admin.PasswordSecretId, admin.PasswordSecretId);
        var deployCred = target.Store.Credentials.Single(c => c.Name == "deploy");
        var key = target.Store.GetKey(deployCred.KeyId)!;
        Assert.Equal(tree.Key.FingerprintSha256, key.FingerprintSha256);
        Assert.NotEqual(tree.Key.Id, key.Id);
        var (privateKey, _) = target.Credentials.GetPrivateKey(key);
        Assert.Equal(tree.Key.FingerprintSha256, SshKeyTools.Inspect(privateKey, null).FingerprintSha256);
        var deploy = target.Store.Sessions.Single(s => s.Name == "deploy-01");
        Assert.Equal(deployCred.Id, deploy.Settings.CredentialId); // session points at the imported key credential
        Assert.NotEqual(tree.DeployCred.Id, deployCred.Id);
    }

    [Fact]
    public void Export_all_imports_under_a_target_folder_when_requested_without_losing_the_tree()
    {
        using var source = new TestEnv();
        Populate(source);
        var text = source.CreateImportExport().Export(new ExportOptions(null, null, IncludeSecrets: false, Passphrase: null));
        using var target = new TestEnv();
        var importedRoot = new Folder { Name = "From old PC" };
        target.Store.SaveFolder(importedRoot);
        var existing = new Session { Name = "already-here", Host = "existing.example.com" };
        target.Store.SaveSessions(new[] { existing });

        var report = target.CreateImportExport().Import(NativeFormat.Deserialize(text, null), importedRoot.Id);
        Assert.Equal(9, report.Folders);
        Assert.Equal(5, report.Sessions);
        // Existing session untouched; the tree hangs below "From old PC" and roots stay top-level sessions under it.
        Assert.NotNull(target.Store.GetSession(existing.Id));
        var paths = FolderPathMap(target.Store);
        Assert.Equal(
            ExpectedFolderPaths.Select(p => "From old PC/" + p).Append("From old PC").OrderBy(x => x),
            paths.Values.OrderBy(x => x));
        Assert.Equal("From old PC/Company/Datacenter 1/Linux Servers", SessionFolderPaths(target.Store)["deploy-01"]);
        Assert.Equal("From old PC", SessionFolderPaths(target.Store)["bastion"]);
        Assert.Equal("From old PC", SessionFolderPaths(target.Store)["Linux template"]);
        Assert.Equal(6, target.Store.Sessions.Count + target.Store.Templates.Count);
    }

    [Fact]
    public void Export_all_roundtrips_through_a_file_and_reimporting_creates_a_second_copy_with_the_same_tree()
    {
        using var dir = new TempDir("scdirtree");
        using var source = new TestEnv();
        Populate(source);
        var text = source.CreateImportExport().Export(new ExportOptions(null, null, IncludeSecrets: false, Passphrase: null));
        var file = dir.Combine("sessionctrl-export-all.json");
        File.WriteAllText(file, text, new UTF8Encoding(false));

        var read = NativeFormat.Deserialize(File.ReadAllText(file), null);
        var report = source.CreateImportExport().Import(read, null); // same PC: adds copies next to the originals
        Assert.Equal(9, report.Folders);
        Assert.Equal(5, report.Sessions);
        var paths = FolderPathMap(source.Store).Values.ToList();
        // Every path now exists twice (original + copy), because folders import as new folders rather than overwriting.
        foreach (var expected in ExpectedFolderPaths) Assert.Equal(2, paths.Count(p => p == expected));
        Assert.Equal(10, source.Store.Sessions.Count + source.Store.Templates.Count);
        Assert.Equal(2, source.Store.Snippets.Count(s => s.Name == "disk")); // the snippet was copied too
    }
}
