using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.ScheduledAccess.Configuration;

namespace Jellyfin.Plugin.ScheduledAccess.Scheduling;

/// <summary>
/// Decide que bibliotecas de temporada estan ocultas en una fecha.
/// </summary>
/// <remarks>
/// Logica pura, como <see cref="ScheduleResolver"/>. No hace falta calcular
/// cuando cambia una temporada: siempre es a medianoche, y el vigilante ya
/// despierta todas las medianoches.
/// </remarks>
public static class SeasonResolver
{
    /// <summary>
    /// Indica si la fecha cae dentro de la temporada, extremos incluidos.
    /// </summary>
    /// <param name="season">Temporada a evaluar.</param>
    /// <param name="moment">Instante de referencia, en hora local.</param>
    /// <returns><c>true</c> si la biblioteca debe verse.</returns>
    public static bool IsInSeason(SeasonalLibrary season, DateTime moment)
    {
        ArgumentNullException.ThrowIfNull(season);

        // Comparar mes y dia como un solo numero evita construir fechas, que
        // fallaria con un 29 de febrero en un anio no bisiesto.
        var today = Key(moment.Month, moment.Day);
        var start = Key(season.StartMonth, season.StartDay);
        var end = Key(season.EndMonth, season.EndDay);

        return start <= end
            ? today >= start && today <= end
            : today >= start || today <= end;
    }

    /// <summary>
    /// Bibliotecas que un usuario no debe ver en la fecha dada.
    /// </summary>
    /// <remarks>
    /// Una biblioteca puede tener varias temporadas (diciembre y julio): basta
    /// con que una este vigente para que se vea.
    /// </remarks>
    /// <param name="seasons">Temporadas configuradas.</param>
    /// <param name="userId">Usuario a evaluar.</param>
    /// <param name="moment">Instante de referencia, en hora local.</param>
    /// <returns>Los ids de las bibliotecas fuera de temporada.</returns>
    public static IReadOnlyCollection<Guid> HiddenLibraries(IEnumerable<SeasonalLibrary> seasons, Guid userId, DateTime moment)
    {
        ArgumentNullException.ThrowIfNull(seasons);

        return seasons
            .Where(s => s.UserIds.Length == 0 || Array.IndexOf(s.UserIds, userId) >= 0)
            .GroupBy(s => s.LibraryId)
            .Where(group => !group.Any(s => IsInSeason(s, moment)))
            .Select(group => group.Key)
            .ToArray();
    }

    private static int Key(int month, int day) => (month * 100) + day;
}
