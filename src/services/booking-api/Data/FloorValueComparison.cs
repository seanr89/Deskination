using BookingApi.Models;

namespace BookingApi.Data;

/// <summary>
/// Structural equality, hashing, and snapshot helpers for <see cref="Location.Floors"/>
/// so EF Core change tracking avoids full JSON serialization during comparisons.
/// </summary>
public static class FloorValueComparison
{
    public static bool AreFloorsEqual(IReadOnlyList<Floor>? left, IReadOnlyList<Floor>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];

            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal) ||
                !string.Equals(a.LocationId, b.LocationId, StringComparison.Ordinal) ||
                !string.Equals(a.Name, b.Name, StringComparison.Ordinal) ||
                a.Level != b.Level ||
                !AreSequencesEqual(a.Zones, b.Zones) ||
                !AreSequencesEqual(a.Elements, b.Elements))
            {
                return false;
            }
        }

        return true;
    }

    public static int GetFloorsHashCode(IReadOnlyList<Floor>? floors)
    {
        if (floors is null)
        {
            return 0;
        }

        var hash = new HashCode();
        hash.Add(floors.Count);

        for (var i = 0; i < floors.Count; i++)
        {
            var floor = floors[i];
            hash.Add(floor.Id, StringComparer.Ordinal);
            hash.Add(floor.LocationId, StringComparer.Ordinal);
            hash.Add(floor.Name, StringComparer.Ordinal);
            hash.Add(floor.Level);
            AddSequenceHash(ref hash, floor.Zones);
            AddSequenceHash(ref hash, floor.Elements);
        }

        return hash.ToHashCode();
    }

    public static IReadOnlyList<Floor> SnapshotFloors(IReadOnlyList<Floor> floors)
    {
        var snapshot = new List<Floor>(floors.Count);
        for (var i = 0; i < floors.Count; i++)
        {
            var floor = floors[i];
            snapshot.Add(floor with
            {
                Zones = floor.Zones.ToList(),
                Elements = floor.Elements?.ToList()
            });
        }

        return snapshot;
    }

    private static bool AreSequencesEqual<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null || left.Count != right.Count)
        {
            return false;
        }

        var comparer = EqualityComparer<T>.Default;
        for (var i = 0; i < left.Count; i++)
        {
            if (!comparer.Equals(left[i], right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static void AddSequenceHash<T>(ref HashCode hash, IReadOnlyList<T>? items)
    {
        if (items is null)
        {
            hash.Add(-1);
            return;
        }

        hash.Add(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            hash.Add(items[i]);
        }
    }
}
