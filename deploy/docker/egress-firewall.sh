#!/usr/bin/env bash
# Refuses traffic from the gannet-egress bridge (Byparr and SearXNG) to private, tailnet, link-local, loopback
# and multicast addresses, and to this host itself. Public addresses stay open.
#   sudo ./egress-firewall.sh apply     # add or refresh the rules
#   sudo ./egress-firewall.sh install   # copy this script to /usr/local/sbin, add a unit that re-applies it whenever Docker starts, apply
#   sudo ./egress-firewall.sh remove    # take the rules and the unit away
# The unit starts before Docker, so the rules are in place before any container starts at boot.
# Needs Docker's iptables firewall back end (docker info: "Firewall Backend: iptables").
set -euo pipefail

BRIDGE=gannet-egress
CHAIN=GANNET-EGRESS
BLOCKED="10.0.0.0/8 172.16.0.0/12 192.168.0.0/16 100.64.0.0/10 169.254.0.0/16 127.0.0.0/8 0.0.0.0/8 192.0.0.0/24 198.18.0.0/15 224.0.0.0/4 240.0.0.0/4"
UNIT=/etc/systemd/system/gannet-egress-firewall.service
SELF=/usr/local/sbin/gannet-egress-firewall

apply() {
  command -v ip6tables >/dev/null || { echo "ip6tables is missing; install it first." >&2; exit 1; }
  # Docker creates DOCKER-USER itself. At boot this runs before Docker, so make it first; Docker keeps it.
  iptables -w -N DOCKER-USER 2>/dev/null || true
  # One atomic transaction: declaring the chain empties it and the rules refill it in the same commit, so
  # traffic is never allowed in between.
  {
    echo "*filter"
    echo ":$CHAIN - [0:0]"
    for net in $BLOCKED; do
      echo "-A $CHAIN -d $net -j REJECT --reject-with icmp-admin-prohibited"
    done
    echo "-A $CHAIN -j RETURN"
    echo "COMMIT"
  } | iptables-restore -w --noflush
  # Forwarded traffic: other machines and other containers. Docker leaves DOCKER-USER alone across restarts.
  iptables -w -C DOCKER-USER -i "$BRIDGE" -j "$CHAIN" 2>/dev/null || iptables -w -I DOCKER-USER -i "$BRIDGE" -j "$CHAIN"
  # Traffic to this host itself (a model server, SSH, anything listening) goes through INPUT, not DOCKER-USER.
  iptables -w -C INPUT -i "$BRIDGE" -m conntrack --ctstate NEW -j REJECT 2>/dev/null \
    || iptables -w -I INPUT -i "$BRIDGE" -m conntrack --ctstate NEW -j REJECT
  # The network has no IPv6 (compose.yaml); refuse any that appears.
  ip6tables -w -C FORWARD -i "$BRIDGE" -j REJECT 2>/dev/null || ip6tables -w -I FORWARD -i "$BRIDGE" -j REJECT
  ip6tables -w -C INPUT -i "$BRIDGE" -j REJECT 2>/dev/null || ip6tables -w -I INPUT -i "$BRIDGE" -j REJECT
}

remove() {
  echo "WARNING: removing the rules. Byparr and SearXNG are no longer filtered: they can reach private, tailnet," >&2
  echo "link-local and host addresses until you run apply or install again." >&2
  iptables -w -D DOCKER-USER -i "$BRIDGE" -j "$CHAIN" 2>/dev/null || true
  iptables -w -D INPUT -i "$BRIDGE" -m conntrack --ctstate NEW -j REJECT 2>/dev/null || true
  ip6tables -w -D FORWARD -i "$BRIDGE" -j REJECT 2>/dev/null || true
  ip6tables -w -D INPUT -i "$BRIDGE" -j REJECT 2>/dev/null || true
  iptables -w -F "$CHAIN" 2>/dev/null || true
  iptables -w -X "$CHAIN" 2>/dev/null || true
  if [ -f "$UNIT" ]; then
    systemctl disable --now gannet-egress-firewall.service || true
    rm -f "$UNIT" "$SELF"
    systemctl daemon-reload
  fi
}

install_unit() {
  install -m 0755 "$0" "$SELF"
  cat > "$UNIT" <<EOF
[Unit]
Description=gannet egress firewall: Byparr and SearXNG cannot reach private addresses
Before=docker.service
PartOf=docker.service

[Service]
Type=oneshot
RemainAfterExit=yes
ExecStart=$SELF apply

[Install]
WantedBy=docker.service
EOF
  systemctl daemon-reload
  systemctl enable --now gannet-egress-firewall.service
}

case "${1:-}" in
  apply|install|remove) [ "$(id -u)" -eq 0 ] || { echo "Run as root: sudo $0 ${1}" >&2; exit 1; } ;;
esac

case "${1:-}" in
  apply) apply ;;
  install) install_unit ;;
  remove) remove ;;
  *) echo "usage: $0 apply|install|remove" >&2; exit 2 ;;
esac
