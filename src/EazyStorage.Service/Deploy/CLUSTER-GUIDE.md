# EazyStorage Symmetric Cluster Guide (1 Node → 3+ Nodes)

EazyStorage clusters run identically on every server: each node runs `eazystore` + local `mariadb` (Galera synchronous replication) + local disk storage, with peer-to-peer content-addressed blob replication (`R=3, W=2`) and zero Redis dependency.

---

## 1. Manual EF Core Migration (Required Before Deploying)

Per repository policy, generate the EF Core migration manually before upgrading existing databases:

```powershell
dotnet ef migrations add AddSymmetricClusterSupport --project src/EazyStorage --startup-project src/EazyStorage.Service
```

In the generated migration's `Up` method, ensure existing single-node rows are backfilled cleanly to `node-1` before creating the composite unique index on `(ObjectVersionId, NodeId)`:

```sql
UPDATE `ObjectVersionStorageLocations`
SET `NodeId` = 'node-1', `ReplicaState` = 'Committed'
WHERE `NodeId` IS NULL OR `NodeId` = '';

UPDATE `MultipartUploadParts`
SET `NodeId` = 'node-1'
WHERE `NodeId` IS NULL OR `NodeId` = '';
```

---

## 2. Backward Compatibility for Existing Single-Node Deployments

Existing single-node installs (`docker-compose.yaml`) require **no config changes** when upgrading:
* `Cluster:Enabled` defaults to `false` and `Cluster:NodeId` defaults to `node-1`.
* Existing `/app/data/DataProtection-Keys/key-*.xml` files are automatically imported into the MariaDB `DataProtectionKeys` table on first boot so existing S3 API keys and login cookies stay valid.
* A persistent `/app/data/.node-identity` GUID prevents a second volume from accidentally claiming `node-1`.

---

## 3. Starting with 1 Node (Cluster-Ready Day 1)

On **Server 1** (`192.168.10.11`), create `.env.node-1`:

```env
NODE_ID=node-1
NODE_IP=192.168.10.11
NODE_FAILURE_DOMAIN=rack-a
CLUSTER_ENABLED=true
CLUSTER_ADVERTISE_ENDPOINT=http://192.168.10.11:8080
CLUSTER_SHARED_SECRET=<generate-64-char-random-secret>
GALERA_PEERS=
GALERA_BOOTSTRAP=true
DATABASE_AUTO_MIGRATE=true
EAZYSTORAGE_DB_PASSWORD=<strong-db-password>
EAZYSTORAGE_ADMIN_PASSWORD=<strong-admin-password>
EAZYSTORAGE_ENCRYPTION_MASTER_KEY=<optional-32-byte-base64-key>
```

Start Node 1:

```bash
docker compose -f docker-compose.cluster.yaml --env-file .env.node-1 up -d
```

Node 1 starts with `DesiredReplicationFactor = 1, MinWriteQuorum = 1`.

---

## 4. Expanding 1 Node → 3 Nodes Later (Online Backfill)

1. Open **Node 1 UI → Cluster → Add node**, enter `node-2` + `192.168.10.12` (and repeat for `node-3` + `192.168.10.13`) to generate `.env.node-2` and `.env.node-3`.
2. Copy `docker-compose.cluster.yaml`, `galera/mariadb-galera-entrypoint.sh`, and `.env.node-2` onto Server 2 and run:
   ```bash
   docker compose -f docker-compose.cluster.yaml --env-file .env.node-2 up -d
   ```
   MariaDB Galera automatically copies the database via SST (`mariabackup`), and `node-2` immediately serves S3 reads (streaming historical blobs from `node-1` until backfill completes).
3. Repeat for **Server 3** (`node-3`).
4. Update `.env.node-1` to set `GALERA_BOOTSTRAP=false`, `DATABASE_AUTO_MIGRATE=false`, and `GALERA_PEERS=192.168.10.11,192.168.10.12,192.168.10.13` so Node 1 rejoins via peers after future reboots.
5. Put a Load Balancer (HAProxy / NGINX / Envoy) in front of `:8080` on all 3 nodes (firewall ports `4567`, `4568`, `4444`, and `/internal/cluster/*` to cluster node IPs only).
6. In **Cluster → Replication & healing policy**, set **Replication factor = 3**, **Write quorum = 2**, and save. The background healer automatically backfills all existing blobs from `node-1` to `node-2` and `node-3` at the configured throttle limit.

---

## 5. MariaDB Galera Full Power-Loss Recovery Runbook

* **If 1 of 3 nodes fails:** Recovery is automatic—just start the failed host again.
* **If all 3 nodes lose power simultaneously:**
  1. Inspect `/var/lib/mysql/grastate.dat` inside `mariadb-data` on all 3 hosts and find the node with `safe_to_bootstrap: 1` (or the highest `seqno`).
  2. On that newest node only, temporarily set `GALERA_BOOTSTRAP=true` and start `mariadb`.
  3. Start the remaining 2 nodes normally (`GALERA_BOOTSTRAP=false`); they will rejoin and sync automatically.
  4. Revert `GALERA_BOOTSTRAP=false` on the bootstrapped node.
