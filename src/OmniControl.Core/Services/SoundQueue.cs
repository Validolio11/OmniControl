using OmniControl.Core.Models;

namespace OmniControl.Core.Services;

/// <summary>
/// The order in which the user wants the sound devices. The first one that is there is used; one that comes back takes its place
/// again. Outputs and microphones have a queue each.
/// </summary>
public static class SoundQueue
{
    /// <summary>Gives every new device a place. True when the queue has changed.</summary>
    /// <param name="present">Devices of one kind that Windows has now.</param>
    public static bool Learn(List<QueuedSound> queue, IReadOnlyList<AudioEndpointInfo> present)
    {
        bool isFirstTime = queue.Count == 0, isChanged = false;
        // At first nothing changes for the user: what works now leads. A monitor is seldom what somebody wants to listen to.
        var arrived = isFirstTime ? present.OrderByDescending(p => p.IsDefault).ThenByDescending(p => p.IsHeadphones).ThenBy(p => p.IsDisplay) : present.AsEnumerable();
        foreach (var device in arrived)
        {
            int at = queue.FindIndex(q => q.Id == device.Id);
            // In another USB port or with a new driver Windows takes it for another device.
            if (at < 0) at = queue.FindIndex(q => q.Name == device.Name && device.Name.Length > 0 && present.All(p => p.Id != q.Id));
            var known = new QueuedSound(device.Id, device.Name);
            if (at >= 0)
            {
                if (queue[at] == known) continue;
                queue[at] = known;
            }
            // Whoever connects new headphones wants to hear them, but the ones already chosen stay before them.
            else if (!isFirstTime && device.IsHeadphones) queue.Insert(AfterHeadphones(queue, present), known);
            else queue.Add(known);
            isChanged = true;
        }
        return isChanged;
    }

    /// <summary>Behind the last of the leading headphones and of the devices that are away.</summary>
    private static int AfterHeadphones(List<QueuedSound> queue, IReadOnlyList<AudioEndpointInfo> present)
    {
        int at = queue.FindIndex(q => present.FirstOrDefault(p => p.Id == q.Id) is { IsHeadphones: false });
        return at < 0 ? queue.Count : at;
    }

    /// <summary>The first of the queue that can be used now.</summary>
    public static string? Choose(IEnumerable<QueuedSound> queue, IEnumerable<AudioEndpointInfo> usable)
    {
        var ids = usable.Select(p => p.Id).ToHashSet();
        return queue.FirstOrDefault(q => ids.Contains(q.Id))?.Id;
    }

    /// <summary>Puts a device on another place, counted from 0. Places outside of the queue are its ends.</summary>
    public static bool Move(List<QueuedSound> queue, string id, int to)
    {
        int from = queue.FindIndex(q => q.Id == id);
        to = Math.Clamp(to, 0, Math.Max(0, queue.Count - 1));
        if (from < 0 || from == to) return false;
        var device = queue[from];
        queue.RemoveAt(from);
        queue.Insert(to, device);
        return true;
    }
}
