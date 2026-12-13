using System.ComponentModel.DataAnnotations;
using EazyStorage.Infrastructure.Entities;

namespace EazyStorage.Service.Cluster;

public sealed class ClusterOptions
{
    public const string SectionName = "Cluster";

    public bool Enabled { get; set; }

    [MaxLength(64)]
    public string NodeId { get; set; } = ObjectVersionStorageLocation.DefaultNodeId;

    [MaxLength(512)]
    public string? AdvertiseEndpoint { get; set; }

    [Range(1, 65535)]
    public int? InternalPort { get; set; }

    public string? SharedSecret { get; set; }

    [MaxLength(64)]
    public string FailureDomain { get; set; } = "default";

    [Range(5, 300)]
    public int HeartbeatIntervalSeconds { get; set; } = 15;

    [Range(5, 600)]
    public int PeerRequestTimeoutSeconds { get; set; } = 120;

    public bool AllowSelfSignedPeerTls { get; set; }

    public string? GaleraPeers { get; set; }

    public string GetEffectiveNodeId() =>
        string.IsNullOrWhiteSpace(NodeId)
            ? ObjectVersionStorageLocation.DefaultNodeId
            : NodeId.Trim();
}
