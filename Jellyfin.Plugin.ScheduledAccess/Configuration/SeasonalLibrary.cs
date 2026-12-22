using System;

namespace Jellyfin.Plugin.ScheduledAccess.Configuration;

#pragma warning disable CA1819

/// <summary>
/// Biblioteca que solo es visible en una epoca del anio.
/// </summary>
/// <remarks>
/// Va aparte de <see cref="ScheduleRule"/> porque dice lo contrario: una regla
/// restringe MIENTRAS esta activa, y esto restringe FUERA de sus fechas. Ademas
/// las reglas compiten entre si (gana la mas corta) y una temporada no puede
/// competir: una franja de dos horas destaparia la biblioteca de Navidad en
/// julio. Por eso se resta siempre, despues de resolver la regla.
///
/// Las fechas no llevan anio: se repiten cada anio. Los valores iniciales
/// cubren el anio entero para que una entrada incompleta no oculte nada.
/// </remarks>
public class SeasonalLibrary
{
    /// <summary>
    /// Gets or sets el id de la biblioteca.
    /// </summary>
    public Guid LibraryId { get; set; }

    /// <summary>
    /// Gets or sets el mes en que empieza a verse, de 1 a 12.
    /// </summary>
    public int StartMonth { get; set; } = 1;

    /// <summary>
    /// Gets or sets el dia del mes en que empieza a verse.
    /// </summary>
    public int StartDay { get; set; } = 1;

    /// <summary>
    /// Gets or sets el mes del ultimo dia visible, de 1 a 12.
    /// </summary>
    public int EndMonth { get; set; } = 12;

    /// <summary>
    /// Gets or sets el ultimo dia visible, incluido.
    /// </summary>
    public int EndDay { get; set; } = 31;

    /// <summary>
    /// Gets or sets los usuarios afectados. Vacio significa todos, incluidos
    /// los que se creen despues.
    /// </summary>
    public Guid[] UserIds { get; set; } = Array.Empty<Guid>();
}

#pragma warning restore CA1819
