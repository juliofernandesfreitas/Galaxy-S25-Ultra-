namespace ControleVentoinhas;

// =====================================================================================
//  Menu do celular (3.5.1): perfis (criar, renomear, apagar), troca automática de perfil
//  (jogo aberto e noite) e ligar/desligar o PC. Tudo na thread da interface.
// =====================================================================================

public partial class MainForm
{
    PowerControl? _power;
    /// <summary>Confere a troca automática e o desligamento agendado.</summary>
    readonly System.Windows.Forms.Timer _clockTimer = new() { Interval = 10_000 };

    PowerControl IRemoteHost.Power => _power ??= MakePower();

    PowerControl MakePower()
    {
        var p = new PowerControl(_cfg, () => _sessions.GameRunning);
        p.Notice += (title, text) => ShowBalloon(6000, title, text, ToolTipIcon.Warning, null);
        return p;
    }

    void InitPhoneMenu()
    {
        _power ??= MakePower();
        _sessions.GameChanged += RememberGame;
        _sessions.GameChanged += EvaluateAutoProfile;
        _clockTimer.Tick += (_, _) =>
        {
            if (_exiting) return;
            EvaluateAutoProfile();
            _power?.Tick();
        };
        _clockTimer.Start();
    }

    /// <summary>Backup vindo do celular: grava por cima e reabre (espera a resposta chegar ao celular).</summary>
    void IRemoteHost.RestoreConfig(AppConfig imported)
    {
        _saver.Cancel();
        imported.SaveTo(AppConfig.FilePath);
        _noSave = true;   // nada grava a config antiga por cima até reabrir
        var t = new System.Windows.Forms.Timer { Interval = 1500 };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); if (!_exiting) Restart(skipSave: true); };
        t.Start();
    }

    void StopPhoneMenu()
    {
        _clockTimer.Stop();
        _power?.Dispose();
    }

    // ---------- Perfis ----------

    public void AddProfile(Profile profile)
    {
        _cfg.Profiles.Add(profile);
        ConfigChanged();
        RefreshProfiles();
    }

    public void RenameProfile(Profile profile, string newName)
    {
        string old = profile.Name;
        profile.Name = newName;
        if (_cfg.ActiveProfile == old) _cfg.ActiveProfile = newName;
        _cfg.AutoProfile.ProfileRenamed(old, newName);
        ConfigChanged();
        RefreshProfiles();
    }

    public void DeleteProfile(Profile profile)
    {
        string name = profile.Name;
        _cfg.Profiles.Remove(profile);
        _cfg.AutoProfile.ProfileRemoved(name);
        if (_cfg.ActiveProfile == name) SwitchProfile(_cfg.Profiles[0].Name);
        else { ConfigChanged(); RefreshProfiles(); }
    }

    void IRemoteHost.AutoProfileChanged()
    {
        _saver.Request();
        EvaluateAutoProfile();
        _gamesReload?.Invoke();
    }

    (string? Profile, string? Reason) IRemoteHost.AutoProfileNow
    {
        get
        {
            var want = WantedAutoProfile(out var reason);
            return want != null && want == _cfg.AutoProfile.Applied ? (want, reason) : (null, null);
        }
    }

    // ---------- Troca automática ----------

    /// <summary>Guarda o jogo que abriu na lista dos vistos (para escolher o perfil dele sem digitar).</summary>
    void RememberGame()
    {
        if (_sessions.Game is { } g && _cfg.AutoProfile.Remember(g.Exe, g.Name)) _saver.Request();
    }

    bool ProfileExists(string? name) => name != null && _cfg.Profiles.Any(p => p.Name == name);

    /// <summary>O perfil que a troca automática quer agora (jogo vence a noite), ou null.</summary>
    string? WantedAutoProfile(out string? reason)
    {
        reason = null;
        var a = _cfg.AutoProfile;
        if (!a.Enabled) return null;
        if (_sessions.GameRunning)
        {
            // Perfil do próprio jogo (3.25) vence o perfil geral de jogo
            if (a.For(_sessions.Game?.Exe) is { } gp && ProfileExists(gp.Profile)) { reason = "game"; return gp.Profile; }
            if (ProfileExists(a.Game)) { reason = "game"; return a.Game; }
        }
        if (a.Night is { } n && ProfileExists(n.Profile) && InWindow(DateTime.Now.TimeOfDay, n.From, n.To)) { reason = "night"; return n.Profile; }
        return null;
    }

    static bool InWindow(TimeSpan now, string from, string to)
    {
        if (!PowerPrefs.TryTime(from, out var f) || !PowerPrefs.TryTime(to, out var t) || f == t) return false;
        return f < t ? now >= f && now < t : now >= f || now < t;   // passa da meia-noite
    }

    /// <summary>
    /// Só age quando o perfil desejado muda (jogo abriu/fechou, começou/terminou a noite).
    /// Se a pessoa trocou o perfil na mão no meio, não volta por cima da escolha dela.
    /// </summary>
    void EvaluateAutoProfile()
    {
        if (_exiting || IsDisposed) return;
        var a = _cfg.AutoProfile;
        string? want = WantedAutoProfile(out var reason);
        if (want == a.Applied) return;

        string? prev = a.Applied;
        bool userTookOver = prev != null && _cfg.ActiveProfile != prev;
        a.Applied = want;
        if (want != null)
        {
            if (prev == null || userTookOver) a.ReturnTo = _cfg.ActiveProfile;
            if (_cfg.ActiveProfile != want)
            {
                SwitchProfile(want);
                ShowBalloon(4000, "Perfil " + want, reason == "game" ? "Jogo aberto: troquei o perfil sozinho." : "Horário da noite: troquei o perfil sozinho.", ToolTipIcon.Info, null);
                return;
            }
        }
        else
        {
            string? back = a.ReturnTo;
            a.ReturnTo = null;
            if (!userTookOver && ProfileExists(back) && _cfg.ActiveProfile != back)
            {
                SwitchProfile(back!);
                ShowBalloon(4000, "Perfil " + back, "A troca automática terminou: voltei ao perfil de antes.", ToolTipIcon.Info, null);
                return;
            }
        }
        _saver.Request();
    }
}
