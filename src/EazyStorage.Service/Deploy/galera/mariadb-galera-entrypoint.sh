#!/bin/sh
set -eu

NODE_ID="${NODE_ID:-node-1}"
NODE_IP="${NODE_IP:?NODE_IP must be set to this host's cluster LAN IP}"
CLUSTER_NAME="${GALERA_CLUSTER_NAME:-eazystorage_cluster}"
PEERS="${GALERA_PEERS:-}"
BOOTSTRAP="${GALERA_BOOTSTRAP:-false}"

cat <<EOF > /etc/mysql/conf.d/99-eazystorage-galera.cnf
[mysqld]
bind-address = 127.0.0.1
default_storage_engine = InnoDB
binlog_format = ROW
innodb_autoinc_lock_mode = 2
innodb_flush_log_at_trx_commit = 2
wsrep_on = ON
wsrep_provider = /usr/lib/galera/libgalera_smm.so
wsrep_cluster_name = "${CLUSTER_NAME}"
wsrep_cluster_address = "gcomm://${PEERS}"
wsrep_node_name = "${NODE_ID}"
wsrep_node_address = "${NODE_IP}:4567"
wsrep_sst_method = mariabackup
wsrep_sst_auth = "root:${MARIADB_ROOT_PASSWORD}"
wsrep_sst_receive_address = "${NODE_IP}:4444"
wsrep_provider_options = "ist.recv_addr=${NODE_IP}:4568"
EOF

if [ "${BOOTSTRAP}" = "true" ] || [ -z "${PEERS}" ]; then
    exec /usr/local/bin/docker-entrypoint.sh mariadbd --wsrep-new-cluster
else
    exec /usr/local/bin/docker-entrypoint.sh mariadbd
fi
