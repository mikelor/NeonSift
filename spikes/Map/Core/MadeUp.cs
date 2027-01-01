namespace MapSpike;

/// <summary>Places nobody took a photo at: most around cities, some along trips between them, a few anywhere. The same every time.</summary>
public static class MadeUp
{
    private static readonly (double Latitude, double Longitude)[] s_cities =
    [
        (47.61, -122.33), (37.77, -122.42), (34.05, -118.24), (40.71, -74.01), (41.88, -87.63), (19.43, -99.13), (4.71, -74.07), (-12.05, -77.04),
        (-22.91, -43.17), (-34.60, -58.38), (64.15, -21.94), (51.51, -0.13), (48.86, 2.35), (52.37, 4.90), (41.39, 2.17), (38.72, -9.14),
        (45.44, 12.32), (48.21, 16.37), (52.52, 13.40), (59.33, 18.07), (37.98, 23.73), (41.01, 28.98), (30.04, 31.24), (-33.92, 18.42),
        (-1.29, 36.82), (25.20, 55.27), (28.61, 77.21), (13.76, 100.50), (1.35, 103.82), (22.32, 114.17), (35.68, 139.69), (-33.87, 151.21),
        (-36.85, 174.76), (-17.71, 178.07), (-13.83, -171.77), (21.31, -157.86),
    ];

    public static List<(long Id, double Latitude, double Longitude)> Places(int count)
    {
        var random = new Random(7);
        List<(long, double, double)> places = new(count);
        for (var id = 1L; id <= count; id++)
        {
            // A few cities hold most photos, as a person's home does.
            var city = s_cities[(int)(s_cities.Length * Math.Pow(random.NextDouble(), 2.5))];
            var kind = random.NextDouble();
            if (kind < 0.9)
            {
                var far = 0.15 * Math.Pow(random.NextDouble(), 3);
                var angle = random.NextDouble() * Math.Tau;
                places.Add((id, city.Latitude + far * Math.Sin(angle), city.Longitude + far * Math.Cos(angle)));
            }
            else if (kind < 0.98)
            {
                places.Add((id, city.Latitude + 6 * (random.NextDouble() - 0.5), city.Longitude + 6 * (random.NextDouble() - 0.5)));
            }
            else
            {
                places.Add((id, 150 * random.NextDouble() - 70, 360 * random.NextDouble() - 180));
            }
        }

        return places;
    }
}
