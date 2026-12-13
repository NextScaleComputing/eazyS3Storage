using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace EazyStorage.Service.Cluster;

public sealed class NodeIdentityStore
{
    private const string IdentityFileName = ".node-identity";
    private readonly string identityFilePath;
    private readonly object syncRoot = new();
    private Guid? cachedInstanceId;

    public NodeIdentityStore(IWebHostEnvironment environment)
        : this(Path.Combine(environment.ContentRootPath, "data"))
    {
    }

    public NodeIdentityStore(string storageRootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageRootPath);
        Directory.CreateDirectory(storageRootPath);
        identityFilePath = Path.Combine(storageRootPath, IdentityFileName);
    }

    public Guid GetOrCreateInstanceId()
    {
        if (cachedInstanceId.HasValue) return cachedInstanceId.Value;

        lock (syncRoot)
        {
            if (cachedInstanceId.HasValue) return cachedInstanceId.Value;

            if (File.Exists(identityFilePath))
            {
                var content = File.ReadAllText(identityFilePath).Trim();
                var parsed = TryParseIdentity(content);
                if (parsed.HasValue)
                {
                    cachedInstanceId = parsed.Value;
                    return parsed.Value;
                }
            }

            var created = Guid.NewGuid();
            var payload = JsonSerializer.Serialize(new NodeIdentityRecord(created, DateTime.UtcNow));
            var tempPath = identityFilePath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(tempPath, payload);
            File.Move(tempPath, identityFilePath, overwrite: true);
            cachedInstanceId = created;
            return created;
        }
    }

    public static string ResolveAdvertiseEndpoint(ClusterOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.AdvertiseEndpoint))
            return options.AdvertiseEndpoint.Trim().TrimEnd('/');

        if (!options.Enabled)
            return string.Empty;

        var candidates = DetectHostLanIPv4Addresses();
        if (candidates.Count == 1)
        {
            var port = options.InternalPort ?? 8080;
            return $"http://{candidates[0]}:{port}";
        }

        if (candidates.Count > 1)
        {
            throw new InvalidOperationException(
                $"Cluster:AdvertiseEndpoint is required because multiple host LAN IPs were detected ({string.Join(", ", candidates)}). Set Cluster__AdvertiseEndpoint explicitly.");
        }

        throw new InvalidOperationException(
            "Cluster:AdvertiseEndpoint is required when Cluster:Enabled is true and no host LAN IPv4 address could be detected.");
    }

    public static IReadOnlyList<string> DetectHostLanIPv4Addresses()
    {
        var results = new List<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (IsVirtualContainerInterface(nic.Name)) continue;

            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IPAddress.IsLoopback(unicast.Address)) continue;
                var ip = unicast.Address.ToString();
                if (ip.StartsWith("169.254.", StringComparison.Ordinal)) continue;
                if (!results.Contains(ip, StringComparer.Ordinal))
                    results.Add(ip);
            }
        }
        return results;
    }

    private static bool IsVirtualContainerInterface(string name) =>
        name.StartsWith("docker", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("br-", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("veth", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("cni", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("flannel", StringComparison.OrdinalIgnoreCase);

    private static Guid? TryParseIdentity(string content)
    {
        if (Guid.TryParse(content, out var direct)) return direct;
        try
        {
            return JsonSerializer.Deserialize<NodeIdentityRecord>(content)?.InstanceId;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record NodeIdentityRecord(Guid InstanceId, DateTime CreatedUtc);
}
