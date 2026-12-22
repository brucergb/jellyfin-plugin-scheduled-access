using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.ScheduledAccess.Configuration;

namespace Jellyfin.Plugin.ScheduledAccess.Scheduling;

/// <summary>
/// Calcula que politica le corresponde a un usuario. No escribe nada.
/// </summary>
public static class PolicyCalculator
{
    /// <summary>
    /// Estado que debe tener la politica con la regla y las temporadas dadas.
    /// </summary>
    /// <remarks>
    /// Parte SIEMPRE del estado original, nunca de la politica actual, para que
    /// reejecutar no acumule etiquetas.
    /// </remarks>
    /// <param name="original">Lo que tenia el usuario sin el plugin.</param>
    /// <param name="rule">Regla vigente, o <c>null</c> si no hay ninguna.</param>
    /// <param name="hiddenLibraries">Bibliotecas fuera de temporada.</param>
    /// <param name="allLibraries">Todas las bibliotecas del servidor.</param>
    /// <returns>El estado deseado.</returns>
    public static PolicyState Desired(
        PolicyState original,
        ScheduleRule? rule,
        IReadOnlyCollection<Guid> hiddenLibraries,
        IReadOnlyCollection<Guid> allLibraries)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(hiddenLibraries);
        ArgumentNullException.ThrowIfNull(allLibraries);

        var desired = original;

        if (rule is not null)
        {
            desired = rule.Mode == TagFilterMode.AllowOnly
                ? desired with { AllowedTags = rule.Tags }
                : desired with { BlockedTags = original.BlockedTags.Union(rule.Tags, StringComparer.OrdinalIgnoreCase).ToArray() };

            // Sin bibliotecas en la regla quedan las originales: asi quitar las
            // bibliotecas de una regla las restaura, igual que las etiquetas.
            if (rule.LibraryIds.Length > 0)
            {
                desired = desired with { EnableAllFolders = false, EnabledFolders = rule.LibraryIds };
            }
        }

        // Las temporadas se restan al final, sobre lo que haya dejado la regla,
        // para que ninguna regla pueda destapar una biblioteca fuera de fecha.
        //
        // Jellyfin no sabe expresar "todas menos esta", asi que "todas" se
        // convierte en una lista. Como se recalcula en cada pasada, una
        // biblioteca nueva entra en la lista en la siguiente. BlockedMediaFolders
        // parece hecho para esto y no lo es: con el puesto, Jellyfin deja de
        // mirar EnabledFolders y abriria las demas bibliotecas.
        var visible = desired.EnableAllFolders ? allLibraries : desired.EnabledFolders;
        if (visible.Any(hiddenLibraries.Contains))
        {
            desired = desired with { EnableAllFolders = false, EnabledFolders = visible.Except(hiddenLibraries).ToArray() };
        }

        return desired;
    }

    /// <summary>
    /// Traslada al estado original lo que un administrador cambio a mano
    /// mientras la restriccion estaba puesta.
    /// </summary>
    /// <remarks>
    /// Sin esto el cambio se perderia: la pasada siguiente volveria a calcular
    /// desde el estado original y lo pisaria. En una franja de horas apenas se
    /// nota; con una biblioteca oculta once meses, el administrador no podria
    /// cambiar los permisos de nadie.
    ///
    /// Solo se traslada la DIFERENCIA con lo ultimo que escribio el plugin.
    /// Copiar la politica entera registraria la restriccion como original.
    /// Aplicarlo dos veces da lo mismo que una.
    /// </remarks>
    /// <param name="original">Estado original registrado.</param>
    /// <param name="applied">Lo ultimo que escribio el plugin.</param>
    /// <param name="current">Lo que hay ahora en la politica.</param>
    /// <param name="allLibraries">Todas las bibliotecas del servidor.</param>
    /// <returns>El estado original con los cambios incorporados.</returns>
    public static PolicyState Absorb(
        PolicyState original,
        PolicyState applied,
        PolicyState current,
        IReadOnlyCollection<Guid> allLibraries)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(applied);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(allLibraries);

        var result = original with
        {
            AllowedTags = MergeTags(original.AllowedTags, applied.AllowedTags, current.AllowedTags),
            BlockedTags = MergeTags(original.BlockedTags, applied.BlockedTags, current.BlockedTags)
        };

        if (current.EnableAllFolders)
        {
            // Solo es un cambio si el plugin lo habia dejado apagado.
            return applied.EnableAllFolders ? result : result with { EnableAllFolders = true };
        }

        if (applied.EnableAllFolders)
        {
            return result with { EnableAllFolders = false, EnabledFolders = current.EnabledFolders };
        }

        var added = current.EnabledFolders.Except(applied.EnabledFolders).ToArray();

        // Una biblioteca borrada del servidor tambien desaparece de la lista, y
        // eso no es que alguien le haya quitado el acceso.
        var removed = applied.EnabledFolders.Except(current.EnabledFolders).Where(allLibraries.Contains).ToArray();

        if (original.EnableAllFolders)
        {
            // Con acceso a todas, anadir no cambia nada; quitar una si obliga a
            // pasar a una lista concreta.
            return removed.Length == 0
                ? result
                : result with { EnableAllFolders = false, EnabledFolders = allLibraries.Except(removed).ToArray() };
        }

        return result with { EnabledFolders = original.EnabledFolders.Except(removed).Union(added).ToArray() };
    }

    private static string[] MergeTags(IReadOnlyList<string> original, IReadOnlyList<string> applied, IReadOnlyList<string> current)
    {
        var ignoreCase = StringComparer.OrdinalIgnoreCase;
        return original
            .Except(applied.Except(current, ignoreCase), ignoreCase)
            .Union(current.Except(applied, ignoreCase), ignoreCase)
            .ToArray();
    }
}
