using System.Numerics;

namespace Vultured;

/// <summary>Local solar time and an approximate sun and moon ephemeris for the physical sky.</summary>
public sealed class TimeOfDay
{
    private static readonly DateOnly DefaultDate = new(2026, 3, 20);
    private static readonly DateOnly NewMoonEpoch = new(2000, 1, 6);
    private const double LunarMonth = 29.53059;
    private double _hour = 12;
    private double _latitude;
    private double _speed = 0.1;
    private DateOnly _date = DefaultDate;

    /// <summary>Local solar time, wrapped into [0, 24). Solar noon is at 12.</summary>
    public double Hour { get => _hour; set => _hour = Wrap(Finite(value), 24); }

    /// <summary>Calendar date used for seasonal declination and lunar phase.</summary>
    public DateOnly Date { get => _date; set => _date = value; }

    /// <summary>Latitude in degrees, north positive. World east is +X and north is -Z.</summary>
    public double Latitude { get => _latitude; set => _latitude = Math.Clamp(Finite(value), -90, 90); }

    /// <summary>Simulated hours per elapsed second. Zero pauses, negative values go backwards.</summary>
    public double Speed { get => _speed; set => _speed = Finite(value); }

    public Vector3 SunDirection => Evaluate().Sun;
    public Vector3 MoonDirection => Evaluate().Moon;

    /// <summary>Visible illuminated fraction, from 0 (new moon) to 1 (full moon).</summary>
    public float MoonPhase => Evaluate().Phase;

    /// <summary>Advances from the supplied simulation step; never reads a clock.</summary>
    public void Advance(double seconds)
    {
        var hour = Finite(_hour + Finite(seconds) * _speed);
        var days = Math.Floor(hour / 24);
        var dayNumber = Math.Clamp(_date.DayNumber + days, 0, DateOnly.MaxValue.DayNumber);
        _date = DateOnly.FromDayNumber((int)dayNumber);
        _hour = Wrap(hour, 24);
    }

    internal CelestialState Evaluate()
    {
        const double obliquity = 23.44 * Math.PI / 180;
        var daysSinceEquinox = _date.DayNumber - DefaultDate.DayNumber + (_hour - 12) / 24;
        var longitude = 2 * Math.PI * daysSinceEquinox / 365.2422;
        var orbit = 2 * Math.PI * Wrap(_date.DayNumber - NewMoonEpoch.DayNumber + (_hour - 18.23) / 24, LunarMonth) / LunarMonth;
        var sun = Equatorial(longitude);
        var moon = Equatorial(longitude + orbit);
        var siderealAngle = sun.Ra + (_hour - 12) * Math.PI / 12;
        var latitude = _latitude * Math.PI / 180;
        return new CelestialState(Horizon(sun), Horizon(moon), (float)((1 - Math.Cos(orbit)) * 0.5));

        static (double Ra, double Dec) Equatorial(double eclipticLongitude) =>
            (Math.Atan2(Math.Cos(obliquity) * Math.Sin(eclipticLongitude), Math.Cos(eclipticLongitude)),
             Math.Asin(Math.Sin(obliquity) * Math.Sin(eclipticLongitude)));

        Vector3 Horizon((double Ra, double Dec) body)
        {
            var cosDec = Math.Cos(body.Dec);
            var sinDec = Math.Sin(body.Dec);
            var angle = siderealAngle - body.Ra;
            var meridian = cosDec * Math.Cos(angle);
            return new Vector3(
                (float)(-cosDec * Math.Sin(angle)),
                (float)(sinDec * Math.Sin(latitude) + meridian * Math.Cos(latitude)),
                (float)(meridian * Math.Sin(latitude) - sinDec * Math.Cos(latitude)));
        }
    }

    private static double Wrap(double value, double period)
    {
        var remainder = value % period;
        return remainder < 0 ? remainder + period : remainder;
    }

    private static double Finite(double value) => double.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
}

internal readonly record struct CelestialState(Vector3 Sun, Vector3 Moon, float Phase);
