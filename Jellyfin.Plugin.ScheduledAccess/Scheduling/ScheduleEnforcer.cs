using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.ScheduledAccess.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Users;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.ScheduledAccess.Scheduling;

/// <summary>
/// Aplica y deshace las restricciones. Es el unico sitio que escribe politicas.
/// </summary>
/// <remarks>
/// Lo invocan tanto el vigilante de franjas como la tarea programada, asi que
/// serializa sus ejecuciones: dos pasadas simultaneas podrian entrelazar la
/// lectura y la escritura de las instantaneas y dejar registrado como "estado
/// original" uno ya restringido, que es la corrupcion irreversible contra la
/// que existe todo este mecanismo.
/// </remarks>
public class ScheduleEnforcer : IDisposable
{
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<ScheduleEnforcer> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="ScheduleEnforcer"/> class.
    /// </summary>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="logger">Instance of the <see cref="ILogger{TCategoryName}"/> interface.</param>
    public ScheduleEnforcer(IUserManager userManager, ILibraryManager libraryManager, ILogger<ScheduleEnforcer> logger)
    {
        _userManager = userManager;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>
    /// Lleva las politicas al estado que corresponde al instante indicado.
    /// </summary>
    /// <param name="moment">Instante de referencia, en hora local.</param>
    /// <param name="cancellationToken">Token de cancelacion.</param>
    /// <returns>Tarea que completa cuando el estado esta aplicado.</returns>
    public async Task ApplyAsync(DateTime moment, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyCoreAsync(moment, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static PolicyState ReadState(UserPolicy policy)
        => new(policy.AllowedTags.ToArray(), policy.BlockedTags.ToArray(), policy.EnableAllFolders, policy.EnabledFolders.ToArray());

    private static PolicyState OriginalState(PolicySnapshot snapshot)
        => new(snapshot.AllowedTags, snapshot.BlockedTags, snapshot.EnableAllFolders, snapshot.EnabledFolders);

    private static void WriteState(UserPolicy policy, PolicyState state)
    {
        policy.AllowedTags = state.AllowedTags.ToArray();
        policy.BlockedTags = state.BlockedTags.ToArray();
        policy.EnableAllFolders = state.EnableAllFolders;
        policy.EnabledFolders = state.EnabledFolders.ToArray();
    }

    private static void SetOriginal(PolicySnapshot snapshot, PolicyState state)
    {
        snapshot.AllowedTags = state.AllowedTags.ToArray();
        snapshot.BlockedTags = state.BlockedTags.ToArray();
        snapshot.EnableAllFolders = state.EnableAllFolders;
        snapshot.EnabledFolders = state.EnabledFolders.ToArray();
    }

    private static void SetApplied(PolicySnapshot snapshot, PolicyState state)
    {
        snapshot.AppliedAllowedTags = state.AllowedTags.ToArray();
        snapshot.AppliedBlockedTags = state.BlockedTags.ToArray();
        snapshot.AppliedEnableAllFolders = state.EnableAllFolders;
        snapshot.AppliedEnabledFolders = state.EnabledFolders.ToArray();
        snapshot.HasAppliedState = true;
    }

    /// <summary>
    /// Guarda las instantaneas en disco.
    /// </summary>
    /// <remarks>
    /// Se escribe sobre la configuracion ACTUAL del plugin, no sobre la que se
    /// leyo al empezar la pasada: si alguien guarda a mitad, Jellyfin cambia el
    /// objeto entero y las instantaneas acabarian en uno ya descartado.
    /// </remarks>
    private static void Persist(Plugin plugin, List<PolicySnapshot> snapshots)
    {
        plugin.Configuration.Snapshots = snapshots.ToArray();
        plugin.SaveConfiguration();
    }

    private async Task ApplyCoreAsync(DateTime moment, CancellationToken cancellationToken)
    {
        var plugin = Plugin.Instance;
        if (plugin is null)
        {
            _logger.LogWarning("Plugin instance is not available; skipping run");
            return;
        }

        var config = plugin.Configuration;
        var snapshots = config.Snapshots.ToList();
        var restrictedUserIds = new HashSet<Guid>();
        var allLibraries = _libraryManager.GetUserRootFolder().Children
            .Where(folder => folder is ICollectionFolder)
            .Select(folder => folder.Id)
            .ToArray();

        // Fase 1: aplicar lo vigente ahora mismo a cada usuario. Las temporadas
        // pueden alcanzar a cualquiera, tenga reglas o no.
        if (config.Enabled)
        {
            var rules = ScheduleResolver.ActiveRules(config.Rules, moment).ToDictionary(rule => rule.UserId);
            var userIds = config.SeasonalLibraries.Length > 0
                ? rules.Keys.Union(_userManager.GetUsersIds()).ToArray()
                : rules.Keys.ToArray();

            foreach (var userId in userIds)
            {
                cancellationToken.ThrowIfCancellationRequested();

                rules.TryGetValue(userId, out var rule);
                var hidden = SeasonResolver.HiddenLibraries(config.SeasonalLibraries, userId, moment);
                if (rule is null && hidden.Count == 0)
                {
                    continue;
                }

                if (await ApplyToUserAsync(plugin, snapshots, userId, rule, hidden, allLibraries, moment).ConfigureAwait(false))
                {
                    restrictedUserIds.Add(userId);
                }
            }
        }

        // Fase 2: deshacer toda instantanea que no respalde una restriccion
        // vigente. La restauracion la conducen las INSTANTANEAS, no las reglas:
        // si la condujeran las reglas, borrar una regla dejaria al usuario
        // restringido para siempre, porque ya no habria nada que recorrer.
        // Esto cubre a la vez regla borrada, franja terminada, dia desmarcado,
        // temporada abierta, usuario cambiado y plugin desactivado.
        foreach (var snapshot in snapshots.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (restrictedUserIds.Contains(snapshot.UserId))
            {
                continue;
            }

            // Solo se descarta si la restauracion se completo. Si fallo, la
            // instantanea sobrevive y el siguiente disparo lo reintenta:
            // descartarla perderia el estado original de forma irreversible.
            if (await RestoreAsync(plugin, snapshots, snapshot, allLibraries).ConfigureAwait(false))
            {
                snapshots.Remove(snapshot);
            }
        }

        Persist(plugin, snapshots);
    }

    /// <summary>
    /// Aplica a un usuario su regla vigente y las temporadas cerradas.
    /// </summary>
    /// <returns>
    /// <c>true</c> si la restriccion quedo aplicada; <c>false</c> si no se pudo
    /// (usuario inexistente o politica ilegible) o no habia nada que
    /// restringir, en cuyo caso la instantanea, si existe, debe restaurarse en
    /// la fase 2.
    /// </returns>
    private async Task<bool> ApplyToUserAsync(
        Plugin plugin,
        List<PolicySnapshot> snapshots,
        Guid userId,
        ScheduleRule? rule,
        IReadOnlyCollection<Guid> hiddenLibraries,
        Guid[] allLibraries,
        DateTime moment)
    {
        var user = _userManager.GetUserById(userId);
        if (user is null)
        {
            _logger.LogWarning("Rule targets a non-existent user {UserId}; ignoring it", userId);
            return false;
        }

        var policy = _userManager.GetUserDto(user).Policy;
        if (policy is null)
        {
            _logger.LogWarning("Could not read the policy for {Username}", user.Username);
            return false;
        }

        var current = ReadState(policy);
        var snapshot = snapshots.Find(s => s.UserId == userId);

        if (snapshot is not null)
        {
            AbsorbManualChanges(snapshot, current, allLibraries, user.Username);

            if (!snapshot.HasFolderState)
            {
                // Instantanea de antes de que el plugin manejara bibliotecas:
                // aquella version no las tocaba, asi que las actuales son las
                // originales. Usar sus valores por defecto dejaria al usuario
                // sin ninguna.
                snapshot.EnableAllFolders = current.EnableAllFolders;
                snapshot.EnabledFolders = current.EnabledFolders.ToArray();
                snapshot.HasFolderState = true;
            }
        }

        var original = snapshot is null ? current : OriginalState(snapshot);
        var desired = PolicyCalculator.Desired(original, rule, hiddenLibraries, allLibraries);

        // Una temporada cerrada no le quita nada a quien ya no veia esa
        // biblioteca: no hay restriccion que registrar ni que deshacer.
        if (rule is null && desired.Matches(original))
        {
            return false;
        }

        // Primera vez que restringimos a este usuario: guardamos su estado
        // original antes de tocarlo, y lo persistimos para poder deshacerlo
        // aunque el servidor se apague con la restriccion puesta.
        //
        // Al encadenar dos franjas seguidas NO se retoma: la instantanea solo
        // se crea si no existe, y solo se borra cuando nada restringe.
        if (snapshot is null)
        {
            snapshot = new PolicySnapshot { UserId = userId, HasFolderState = true };
            SetOriginal(snapshot, original);
            snapshots.Add(snapshot);

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation(
                    "Policy snapshot saved for {Username} (allowed={Allowed}, blocked={Blocked}, allFolders={AllFolders}, folders={Folders})",
                    user.Username,
                    snapshot.AllowedTags.Length,
                    snapshot.BlockedTags.Length,
                    snapshot.EnableAllFolders,
                    snapshot.EnabledFolders.Length);
            }
        }

        // Esta pasada corre muchas veces al dia, casi siempre sin cambios.
        // Escribir la politica invalida cachés del servidor y genera ruido en
        // el log, asi que solo se escribe si algo cambia de verdad.
        if (current.Matches(desired))
        {
            SetApplied(snapshot, current);
            return true;
        }

        snapshot.HasAppliedState = false;
        Persist(plugin, snapshots);

        WriteState(policy, desired);
        await _userManager.UpdatePolicyAsync(userId, policy).ConfigureAwait(false);

        // Se relee en vez de dar por bueno lo pedido: Jellyfin puede normalizar
        // las etiquetas al guardarlas, y esa diferencia se confundiria en la
        // pasada siguiente con un cambio hecho a mano.
        var written = _userManager.GetUserById(userId) is { } updated ? _userManager.GetUserDto(updated).Policy : null;
        if (written is not null)
        {
            SetApplied(snapshot, ReadState(written));
        }

        Persist(plugin, snapshots);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation(
                "Restriction applied to {Username} at {Time} in {Mode} mode with {Tags} tags and {Libraries} libraries; {Hidden} out of season",
                user.Username,
                moment.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                rule?.Mode.ToString() ?? "season-only",
                rule?.Tags.Length ?? 0,
                rule?.LibraryIds.Length ?? 0,
                hiddenLibraries.Count);
        }

        return true;
    }

    private void AbsorbManualChanges(PolicySnapshot snapshot, PolicyState current, Guid[] allLibraries, string username)
    {
        if (!snapshot.HasAppliedState)
        {
            return;
        }

        var applied = new PolicyState(
            snapshot.AppliedAllowedTags,
            snapshot.AppliedBlockedTags,
            snapshot.AppliedEnableAllFolders,
            snapshot.AppliedEnabledFolders);

        if (applied.Matches(current))
        {
            return;
        }

        SetOriginal(snapshot, PolicyCalculator.Absorb(OriginalState(snapshot), applied, current, allLibraries));

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Access settings for {Username} were edited while restricted; keeping those changes", username);
        }
    }

    /// <summary>
    /// Devuelve la politica de un usuario al estado guardado en su instantanea.
    /// </summary>
    /// <returns>
    /// <c>true</c> si la instantanea puede descartarse (se restauro, o el
    /// usuario ya no existe); <c>false</c> si debe conservarse para reintentar.
    /// </returns>
    private async Task<bool> RestoreAsync(Plugin plugin, List<PolicySnapshot> snapshots, PolicySnapshot snapshot, Guid[] allLibraries)
    {
        var user = _userManager.GetUserById(snapshot.UserId);
        if (user is null)
        {
            // El usuario ya no existe: no hay politica que restaurar, asi que
            // la instantanea solo es ruido.
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Discarded orphaned snapshot for {UserId}", snapshot.UserId);
            }

            return true;
        }

        var policy = _userManager.GetUserDto(user).Policy;
        if (policy is null)
        {
            _logger.LogWarning(
                "Could not read the policy for {Username}; keeping the snapshot to retry",
                user.Username);
            return false;
        }

        var current = ReadState(policy);
        AbsorbManualChanges(snapshot, current, allLibraries, user.Username);

        var original = OriginalState(snapshot);

        // Las bibliotecas solo se tocan si la instantanea las capturo. Una
        // guardada por una version anterior no las lleva, y aplicar sus valores
        // por defecto dejaria al usuario sin acceso a ninguna.
        if (!snapshot.HasFolderState)
        {
            original = original with { EnableAllFolders = current.EnableAllFolders, EnabledFolders = current.EnabledFolders };
            _logger.LogWarning(
                "Snapshot for {Username} predates library support; restoring tags only and leaving libraries untouched",
                user.Username);
        }

        snapshot.HasAppliedState = false;
        Persist(plugin, snapshots);

        WriteState(policy, original);
        await _userManager.UpdatePolicyAsync(snapshot.UserId, policy).ConfigureAwait(false);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Policy restored for {Username}", user.Username);
        }

        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Releases the resources used by this instance.
    /// </summary>
    /// <param name="disposing">Whether managed resources should be released.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _gate.Dispose();
        }
    }
}
