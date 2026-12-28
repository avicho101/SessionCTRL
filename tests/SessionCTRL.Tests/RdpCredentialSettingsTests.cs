using System.Reflection;
using System.Text.Json;
using SessionCTRL.Core.ImportExport;
using SessionCTRL.Core.Models;
using SessionCTRL.Core.Settings;
using SessionCTRL.Infrastructure.Services;

namespace SessionCTRL.Tests;

/// <summary>
/// The RDP-only credential profile in Connection defaults: an inheritable setting that replaces the general
/// credential for Remote Desktop sessions while SSH/SFTP sessions keep the general one.
/// </summary>
public sealed class RdpCredentialSettingsTests
{
    private static CredentialProfile Save(TestEnv env, string name, string user, string password)
        => env.Credentials.Save(new CredentialProfile { Name = name, Kind = CredentialKind.Password, Username = user, Domain = "CORP" }, password);

    private static Session Rdp(string name, Guid? folderId = null) => new() { Name = name, Host = name + ".example.com", Protocol = ConnectionProtocol.Rdp, FolderId = folderId };

    [Fact]
    public void Rdp_credential_is_an_inheritable_rdp_only_setting_with_no_default()
    {
        var prop = typeof(SettingsBag).GetProperty(nameof(SettingsBag.RdpCredentialId));
        Assert.NotNull(prop);
        var meta = prop!.GetCustomAttribute<SettingAttribute>();
        Assert.NotNull(meta);
        Assert.Equal("RDP", meta!.Category);
        Assert.Equal(new[] { ConnectionProtocol.Rdp }, meta.Protocols); // hidden in SSH/SFTP session editors, shown in Connection defaults and folder/RDP editors
        Assert.Equal(typeof(Guid?), prop.PropertyType);
        Assert.Contains(prop, SettingsBag.Properties);

        var defaults = SettingsBag.CreateBuiltInDefaults();
        Assert.Null(defaults.RdpCredentialId); // built-in: no RDP-specific credential, the general one is used
        Assert.NotEmpty(SettingsBag.Properties);
    }

    [Fact]
    public void Effective_credential_prefers_the_rdp_profile_for_rdp_only()
    {
        var general = Guid.NewGuid();
        var rdp = Guid.NewGuid();
        var both = new SettingsBag { CredentialId = general, RdpCredentialId = rdp };
        Assert.Equal(rdp, both.EffectiveCredentialId(ConnectionProtocol.Rdp));
        Assert.Equal(general, both.EffectiveCredentialId(ConnectionProtocol.Ssh));
        Assert.Equal(general, both.EffectiveCredentialId(ConnectionProtocol.Sftp));

        var generalOnly = new SettingsBag { CredentialId = general };
        Assert.Equal(general, generalOnly.EffectiveCredentialId(ConnectionProtocol.Rdp)); // no RDP profile: fall back to the general one

        var rdpOnly = new SettingsBag { RdpCredentialId = rdp };
        Assert.Equal(rdp, rdpOnly.EffectiveCredentialId(ConnectionProtocol.Rdp));
        Assert.Null(rdpOnly.EffectiveCredentialId(ConnectionProtocol.Ssh)); // SSH does not borrow the RDP credential

        // Guid.Empty is the editor's explicit "None": behaves like no RDP-specific profile.
        var cleared = new SettingsBag { CredentialId = general, RdpCredentialId = Guid.Empty };
        Assert.Equal(general, cleared.EffectiveCredentialId(ConnectionProtocol.Rdp));
        Assert.Null(new SettingsBag().EffectiveCredentialId(ConnectionProtocol.Rdp)); // nothing set at all
    }

    [Fact]
    public void Rdp_credential_inherits_from_global_defaults_through_folders_and_can_be_overridden_or_reset()
    {
        using var env = new TestEnv();
        var general = Save(env, "general-ssh", "ops", "pw-gen");
        var rdpGlobal = Save(env, "rdp-global", "admin", "pw-global");
        var rdpFolder = Save(env, "rdp-folder", "lab-admin", "pw-folder");
        var rdpSession = Save(env, "rdp-session", "special", "pw-session");
        env.Settings.Update(s =>
        {
            s.ConnectionDefaults.CredentialId = general.Id;
            s.ConnectionDefaults.RdpCredentialId = rdpGlobal.Id;
        });

        var company = new Folder { Name = "Company" };
        env.Store.SaveFolder(company);
        var dc = new Folder { Name = "DC", ParentId = company.Id };
        dc.Defaults.RdpCredentialId = rdpFolder.Id;
        env.Store.SaveFolder(dc);
        var reset = new Folder { Name = "Reset", ParentId = dc.Id };
        reset.Defaults.RdpCredentialId = Guid.Empty; // explicit None at folder level -> back to the general credential
        env.Store.SaveFolder(reset);

        var sshSession = new Session { Name = "ssh-1", Host = "ssh.example.com", Protocol = ConnectionProtocol.Ssh, FolderId = company.Id };
        sshSession.Settings.RdpCredentialId = rdpSession.Id; // even if an RDP credential is set on an SSH session, SSH ignores it
        var rdpInheritsGlobal = Rdp("rdp-global", company.Id);
        var rdpInheritsFolder = Rdp("rdp-folder", dc.Id);
        var rdpResetFolder = Rdp("rdp-reset", reset.Id);
        var rdpOwn = Rdp("rdp-own", dc.Id);
        rdpOwn.Settings.RdpCredentialId = rdpSession.Id;
        env.Store.SaveSessions(new[] { sshSession, rdpInheritsGlobal, rdpInheritsFolder, rdpResetFolder, rdpOwn });

        Assert.Equal(rdpGlobal.Id, env.Settings.Resolve(rdpInheritsGlobal).EffectiveCredentialId(ConnectionProtocol.Rdp));
        Assert.Equal(general.Id, env.Settings.Resolve(rdpInheritsGlobal).EffectiveCredentialId(ConnectionProtocol.Ssh));
        Assert.Equal(rdpFolder.Id, env.Settings.Resolve(rdpInheritsFolder).EffectiveCredentialId(ConnectionProtocol.Rdp));
        Assert.Equal(general.Id, env.Settings.Resolve(rdpResetFolder).EffectiveCredentialId(ConnectionProtocol.Rdp));
        Assert.Equal(rdpSession.Id, env.Settings.Resolve(rdpOwn).EffectiveCredentialId(ConnectionProtocol.Rdp));
        Assert.Equal(general.Id, env.Settings.Resolve(sshSession).EffectiveCredentialId(ConnectionProtocol.Ssh));
        // A child folder without its own value inherits the parent folder's RDP credential.
        var leaf = new Folder { Name = "Leaf", ParentId = dc.Id };
        env.Store.SaveFolder(leaf);
        var rdpLeaf = Rdp("rdp-leaf", leaf.Id);
        env.Store.SaveSessions(new[] { rdpLeaf });
        Assert.Equal(rdpFolder.Id, env.Settings.Resolve(rdpLeaf).EffectiveCredentialId(ConnectionProtocol.Rdp));
    }

    [Fact]
    public void Export_and_import_remap_the_rdp_credential_on_sessions_and_folder_defaults()
    {
        using var source = new TestEnv();
        var general = Save(source, "general-ssh", "ops", "pw-gen");
        var rdpOnly = Save(source, "rdp-only", "rdp-admin", "pw-rdp");
        var folder = new Folder { Name = "Servers" };
        folder.Defaults.RdpCredentialId = rdpOnly.Id; // referenced ONLY through the RDP credential
        source.Store.SaveFolder(folder);
        var rdpInherits = Rdp("rdp-inherits", folder.Id);
        var rdpOwn = Rdp("rdp-own");
        rdpOwn.Settings.RdpCredentialId = rdpOnly.Id;
        rdpOwn.Settings.CredentialId = general.Id;
        var ssh = new Session { Name = "ssh-1", Host = "ssh.example.com", Protocol = ConnectionProtocol.Ssh };
        ssh.Settings.CredentialId = general.Id;
        source.Store.SaveSessions(new[] { rdpInherits, rdpOwn, ssh });

        var text = source.CreateImportExport().Export(new ExportOptions(null, null, IncludeSecrets: false, Passphrase: null));
        var doc = NativeFormat.Deserialize(text, null);
        // The RDP-only credential must travel even though no session uses it as its general credential.
        Assert.Contains(doc.Credentials, c => c.Name == "rdp-only");
        Assert.Contains(doc.Credentials, c => c.Name == "general-ssh");
        Assert.Equal(rdpOnly.Id, doc.Folders.Single(f => f.Name == "Servers").Defaults.RdpCredentialId);
        Assert.Equal(rdpOnly.Id, doc.Sessions.Single(s => s.Name == "rdp-own").Settings.RdpCredentialId);
        Assert.Null(doc.Sessions.Single(s => s.Name == "rdp-inherits").Settings.RdpCredentialId);

        using var target = new TestEnv();
        var report = target.CreateImportExport().Import(doc, null);
        Assert.Equal(3, report.Sessions);
        Assert.Equal(2, report.Credentials);
        var importedRdp = target.Store.Credentials.Single(c => c.Name == "rdp-only");
        var importedGeneral = target.Store.Credentials.Single(c => c.Name == "general-ssh");
        Assert.NotEqual(rdpOnly.Id, importedRdp.Id);
        var importedFolder = target.Store.Folders.Single(f => f.Name == "Servers");
        var tInherits = target.Store.Sessions.Single(s => s.Name == "rdp-inherits");
        var tOwn = target.Store.Sessions.Single(s => s.Name == "rdp-own");
        var tSsh = target.Store.Sessions.Single(s => s.Name == "ssh-1");
        Assert.Equal(importedRdp.Id, importedFolder.Defaults.RdpCredentialId);
        Assert.Equal(importedRdp.Id, tOwn.Settings.RdpCredentialId);
        Assert.Equal(importedRdp.Id, target.Settings.Resolve(tInherits).EffectiveCredentialId(ConnectionProtocol.Rdp));
        Assert.Equal(importedGeneral.Id, target.Settings.Resolve(tOwn).EffectiveCredentialId(ConnectionProtocol.Ssh));
        Assert.Equal(importedGeneral.Id, tOwn.Settings.CredentialId);
        Assert.Equal(importedGeneral.Id, target.Settings.Resolve(tSsh).EffectiveCredentialId(ConnectionProtocol.Ssh));
        Assert.Null(target.Settings.Resolve(tInherits).CredentialId); // no general credential here: RDP uses the RDP-only profile
    }

    [Fact]
    public void Encrypted_export_with_secrets_also_restores_the_password_of_the_rdp_only_credential()
    {
        using var source = new TestEnv();
        var rdpOnly = Save(source, "rdp-only", "rdp-admin", "pw-rdp");
        var rdp = Rdp("rdp-own");
        rdp.Settings.RdpCredentialId = rdpOnly.Id;
        source.Store.SaveSessions(new[] { rdp });
        const string passphrase = "rdp credential export passphrase";
        var text = source.CreateImportExport().Export(new ExportOptions(null, null, IncludeSecrets: true, Passphrase: passphrase));
        Assert.True(NativeFormat.IsEncrypted(text));
        Assert.DoesNotContain("pw-rdp", text);

        using var target = new TestEnv();
        target.CreateImportExport().Import(NativeFormat.Deserialize(text, passphrase), null);
        var imported = target.Store.Credentials.Single(c => c.Name == "rdp-only");
        Assert.Equal("pw-rdp", target.Credentials.GetPassword(imported));
        Assert.Equal(imported.Id, target.Settings.Resolve(target.Store.Sessions.Single()).EffectiveCredentialId(ConnectionProtocol.Rdp));
    }

    [Fact]
    public void Imported_settings_drop_only_the_rdp_credential_that_does_not_exist_on_this_pc()
    {
        using var env = new TestEnv();
        var existing = Save(env, "rdp-existing", "admin", "pw");

        var missing = new AppSettings();
        missing.ConnectionDefaults.CredentialId = existing.Id;
        missing.ConnectionDefaults.RdpCredentialId = Guid.NewGuid();
        env.Settings.ImportSettingsJson(JsonSerializer.Serialize(missing, Json.Indented));
        Assert.Equal(existing.Id, env.Settings.Current.ConnectionDefaults.CredentialId);
        Assert.Null(env.Settings.Current.ConnectionDefaults.RdpCredentialId);

        var valid = new AppSettings();
        valid.ConnectionDefaults.RdpCredentialId = existing.Id;
        env.Settings.ImportSettingsJson(JsonSerializer.Serialize(valid, Json.Indented));
        Assert.Equal(existing.Id, env.Settings.Current.ConnectionDefaults.RdpCredentialId);
    }

    [Fact]
    public void Credential_usage_count_includes_rdp_credential_references_on_sessions_and_folder_defaults()
    {
        using var env = new TestEnv();
        var rdpCred = Save(env, "rdp-only", "admin", "pw");
        var folder = new Folder { Name = "Servers" };
        folder.Defaults.RdpCredentialId = rdpCred.Id;
        env.Store.SaveFolder(folder);
        var a = Rdp("rdp-a"); a.Settings.RdpCredentialId = rdpCred.Id;
        var b = new Session { Name = "ssh-b", Host = "b.example.com", Protocol = ConnectionProtocol.Ssh }; b.Settings.CredentialId = rdpCred.Id;
        env.Store.SaveSessions(new[] { a, b });
        Assert.Equal(3, env.Store.CountCredentialUsage(rdpCred.Id)); // session a (RdpCredentialId) + session b (CredentialId) + folder default
    }
}
