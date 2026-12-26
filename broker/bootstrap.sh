#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
if [ "$#" -lt 2 ]; then echo "Usage: $0 <broker DNS name> <broker LAN IP>"; exit 2; fi
host=$1; ip=$2
[[ "$host" =~ ^[a-zA-Z0-9.-]+$ ]] && [[ "$ip" =~ ^[0-9.]+$ ]] || { echo "Invalid hostname/IP"; exit 2; }
if [ -e secrets/ca.key ] || [ -e secrets/passwords ] || [ -e .env ]; then echo "Existing credentials or configuration found; refusing to overwrite"; exit 1; fi
umask 077
mkdir -p secrets
openssl req -x509 -newkey rsa:3072 -sha256 -days 3650 -nodes -keyout secrets/ca.key -out secrets/ca.crt -subj '/CN=Zatch Local CA'
openssl req -new -newkey rsa:2048 -nodes -keyout secrets/server.key -out secrets/server.csr -subj "/CN=$host"
printf 'subjectAltName=DNS:%s,IP:%s\nextendedKeyUsage=serverAuth\n' "$host" "$ip" > secrets/server.ext
openssl x509 -req -in secrets/server.csr -CA secrets/ca.crt -CAkey secrets/ca.key -CAcreateserial -out secrets/server.crt -days 825 -sha256 -extfile secrets/server.ext
: > secrets/passwords
for account in display windows linux; do
  secret=$(openssl rand -hex 24)
  printf '%s=%s\n' "$account" "$secret" >> secrets/credentials.env
  docker run --rm -v "$PWD/secrets:/secrets" eclipse-mosquitto:2.0.22 mosquitto_passwd -b /secrets/passwords "$account" "$secret"
done
# The container daemon runs as uid 1883; use narrowly scoped read permissions.
sudo chown 1883:1883 secrets/server.key secrets/passwords
sudo chmod 600 secrets/server.key secrets/passwords
chmod 644 secrets/ca.crt secrets/server.crt
chmod 755 secrets
printf 'MQTT_BIND=%s\n' "$ip" > .env
echo "Credentials: $PWD/secrets/credentials.env (private). CA: $PWD/secrets/ca.crt."
echo "Keep ca.key private and offline if possible. Start with docker compose up -d."
