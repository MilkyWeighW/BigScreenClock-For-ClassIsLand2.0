using System.Collections;
using System.Reflection;
using ClassIsland.Core.Abstractions.Services;
using LargeScreenClockRevived.Helpers;
using LargeScreenClockRevived.Models;
using Microsoft.Extensions.DependencyInjection;

namespace LargeScreenClockRevived.Services;

public readonly record struct EarthquakeReading(EarthquakeAlert? Alert, string? EventKey);

public sealed class EarthquakeReader
{

    private const string ProviderGuid = "B27C0AF3-C917-44DE-A61D-8010C3F3FB92";

    private const string ProviderTypeName = "EarthquakeNotificationProvider";

    private const string CalculatorTypeName = "EarthquakeWarning.Calculators.HuaniaEarthQuakeCalculator";

    private readonly IServiceProvider _serviceProvider;

    private const int ProviderCacheSeconds = 30;

    private static readonly string[] EventKeyProperties = { "E2Id", "EventId" };

    private readonly Dictionary<(Type Type, string Name, bool IsPublic), PropertyInfo?> _propCache = new();
    private readonly Dictionary<(Type Type, string Name, int Arity), MethodInfo?> _methodCache = new();

    private object? _cachedSettings;
    private DateTime _cachedSettingsAt;

    private Type? _calculatorType;
    private bool _calculatorResolved;

    public EarthquakeReader(IServiceProvider serviceProvider) => _serviceProvider = serviceProvider;

    public bool IsAvailable()
    {
        try
        {
            return FindProviderSettings() is not null;
        }
        catch
        {
            return false;
        }
    }

    public EarthquakeReading Read(DateTime now)
    {
        try
        {
            var settings = FindProviderSettings();
            if (settings is null) return default;

            var info = GetProp(settings, "EarthquakeInfo");
            if (info is null) return default;

            var eventKey = EventKeyOf(info);
            var placeName = GetProp(info, "PlaceName") as string;
            var magnitude = GetDouble(info, "Magnitude") ?? 0;
            var shockTime = GetProp(info, "ShockTime") as string;
            var depth = GetDouble(info, "Depth");
            var quakeLat = GetDouble(info, "Latitude");
            var quakeLon = GetDouble(info, "Longitude");

            var myLat = GetDouble(settings, "Latitude") ?? 0;
            var myLon = GetDouble(settings, "Longitude") ?? 0;
            var threshold = GetDouble(settings, "Threshold") ?? 0;

            if (Math.Abs(myLat) < 0.01 && Math.Abs(myLon) < 0.01) return new EarthquakeReading(null, eventKey);
            if (quakeLat is null || quakeLon is null) return new EarthquakeReading(null, eventKey);

            var calculator = GetCalculatorType(settings.GetType());
            var distance = Calc(calculator, "GetDistance", myLat, myLon, quakeLat.Value, quakeLon.Value)
                           ?? HaversineKm(myLat, myLon, quakeLat.Value, quakeLon.Value);

            var depthKm = depth is > 0 ? depth.Value : 10.0;

            var intensity = Calc(calculator, "GetIntensity", magnitude, distance, depthKm, quakeLon.Value)
                                        ?? Calc(calculator, "GetIntensity", magnitude, distance)
                                        ?? FallbackIntensity(magnitude, distance);

            var countdown = Calc(calculator, "GetCountDownSeconds", depthKm, distance)
                            ?? FallbackCountdownSeconds(depthKm, distance);

            var alert = EarthquakeAlertBuilder.Build(placeName, magnitude, shockTime, intensity, threshold,
                countdown, now);
            return new EarthquakeReading(alert, eventKey);
        }
        catch
        {

            return default;
        }
    }

    private string? EventKeyOf(object info)
    {
        foreach (var name in EventKeyProperties)
        {
            var value = GetProp(info, name)?.ToString();
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }

        var place = GetProp(info, "PlaceName") as string;
        if (string.IsNullOrWhiteSpace(place)) return null;
        return $"{place}|{GetProp(info, "ShockTime")}";
    }

    private object? FindProviderSettings()
    {
        var now = DateTime.UtcNow;
        if (_cachedSettings is not null && (now - _cachedSettingsAt).TotalSeconds < ProviderCacheSeconds)
            return _cachedSettings;

        try
        {
            var settings = FindProviderSettingsCore();
            _cachedSettings = settings;
            _cachedSettingsAt = now;
            return settings;
        }
        catch
        {

            return _cachedSettings;
        }
    }

    private object? FindProviderSettingsCore()
    {
        var host = _serviceProvider.GetService<INotificationHostService>();
        if (host is null) return null;

        var providersProp = host.GetType().GetProperty("NotificationProviders",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (providersProp?.GetValue(host) is not IEnumerable providers) return null;

        foreach (var registerInfo in providers)
        {
            var provider = GetProp(registerInfo, "ProviderInstance");
            if (provider is null) continue;

            var guid = GetProp(provider, "ProviderGuid");
            var isTarget = guid?.ToString()?.Equals(ProviderGuid, StringComparison.OrdinalIgnoreCase) == true
                           || provider.GetType().Name == ProviderTypeName;
            if (!isTarget) continue;

            return GetProp(provider, "Settings") ?? GetProp(provider, "SettingsInternal", isPublic: false);
        }

        return null;
    }

    private double? Calc(Type? calculator, string methodName, params double[] args)
    {
        if (calculator is null) return null;

        var key = (calculator, methodName, args.Length);
        if (!_methodCache.TryGetValue(key, out var method))
        {
            method = FindOverload(calculator, methodName, args.Length);
            _methodCache[key] = method;
        }

        if (method is null) return null;

        try
        {
            var result = method.Invoke(null, args.Cast<object?>().ToArray());
            return result is null ? null : Convert.ToDouble(result);
        }
        catch
        {
            return null;
        }
    }

    private Type? GetCalculatorType(Type settingsType)
    {
        if (_calculatorResolved && _calculatorType?.Assembly == settingsType.Assembly)
            return _calculatorType;

        _calculatorResolved = true;
        _calculatorType = settingsType.Assembly.GetType(CalculatorTypeName);
        return _calculatorType;
    }

    internal static MethodInfo? FindOverload(Type? calculator, string methodName, int arity)
            => StaticOverloadFinder.Find(calculator, methodName, arity, typeof(double), typeof(double));

    private object? GetProp(object? target, string name, bool isPublic = true)
    {
        if (target is null) return null;

        var type = target.GetType();
        var key = (type, name, isPublic);
        if (!_propCache.TryGetValue(key, out var property))
        {
            var flags = BindingFlags.Instance | BindingFlags.Public
                        | (isPublic ? BindingFlags.Default : BindingFlags.NonPublic);
            property = type.GetProperty(name, flags);
            _propCache[key] = property;
        }

        return property?.GetValue(target);
    }

    private double? GetDouble(object? target, string name)
    {
        var value = GetProp(target, name);
        return value is null ? null : Convert.ToDouble(value);
    }

    private static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double earthRadius = 6378.137;
        var radLat1 = Math.PI / 180 * lat1;
        var radLng1 = Math.PI / 180 * lon1;
        var radLat2 = Math.PI / 180 * lat2;
        var radLng2 = Math.PI / 180 * lon2;
        var a = radLat1 - radLat2;
        var b = radLng1 - radLng2;
        return 2 * Math.Asin(Math.Sqrt(Math.Pow(Math.Sin(a / 2), 2) +
                                       Math.Cos(radLat1) * Math.Cos(radLat2) * Math.Pow(Math.Sin(b / 2), 2)))
               * earthRadius;
    }

    private static double FallbackIntensity(double magnitude, double distance)
    {
        var value = magnitude * 1.363 + 2.941 - Math.Log(distance + 7.0) * 1.494;
        return value < 0 ? 0 : value;
    }

    private static double FallbackCountdownSeconds(double depth, double distance)
            => Math.Sqrt(distance * distance + depth * depth) / 3.5;
}
