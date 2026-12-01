#!/usr/bin/env bash
# Refuses traffic from the gannet-egress bridge (Byparr and SearXNG) to private, tailnet, link-local, loopback
# and multicast addresses, and to this host itself. Public addresses stay open.
#   sudo ./egress-firewall.sh apply     # add or refresh the rules
#   sudo ./egress-firewall.sh install   # copy this script to /usr/local/sbin, add a unit that re-applies it whenever Docker starts, apply
#   sudo ./egress-firewall.sh remove    # take the rules and the unit away
# Needs Docker's iptables firewall back end (docker info: "Firewall Backend: iptables").
set -euo pipefail

BRIDGE=gannet-egress
CHAIN=GANNET-EGRESS
BLOCKED="10.0.0.0/8 172.16.0.0/12 192.168.0.0/16 100.64.0.0/10 169.254.0.0/16 127.0.0.0/8 0.0.0.0/8 224.0.0.0/4 240.0.0.0/4"
UNIT=/etc/systemd/system/gannet-egress-firewall.service
SELF=/usr/local/sbin/gannet-egress-firewall

apply() {
  iptables -N "$CHAIN" 2>/dev/null || iptables -F "$CHAIN"
  for net in $BLOCKED; do
    iptables -A "$CHAIN" -d "$net" -j REJECT --reject-with icmp-admin-prohibited
  done
  iptables -A "$CHAIN" -j RETURN
  # Forwarded traffic: other machines and other containers. Docker leaves DOCKER-USER alone across restarts.
  iptables -C DOCKER-USER -i "$BRIDGE" -j "$CHAIN" 2>/dev/null || iptables -I DOCKER-USER -i "$BRIDGE" -j "$CHAIN"
  # Traffic to this host itself (a model server, SSH, anything listening) goes through INPUT, not DOCKER-USER.
  iptables -C INPUT -i "$BRIDGE" -m conntrack --ctstate NEW -j REJECT 2>/dev/null \
    || iptables -I INPUT -i "$BRIDGE" -m conntrack --ctstate NEW -j REJECT
  # The network has no IPv6 (compose.yaml); refuse any that appears.
  ip6tables -C FORWARD -i "$BRIDGE" -j REJECT 2>/dev/null || ip6tables -I FORWARD -i "$BRIDGE" -j REJECT
  ip6tables -C INPUT -i "$BRIDGE" -j REJECT 2>/dev/null || ip6tables -I INPUT -i "$BRIDGE" -j REJECT
}

remove() {
  iptables -D DOCKER-USER -i "$BRIDGE" -j "$CHAIN" 2>/dev/null || true
  iptables -D INPUT -i "$BRIDGE" -m conntrack --ctstate NEW -j REJECT 2>/dev/null || true
  ip6tables -D FORWARD -i "$BRIDGE" -j REJECT 2>/dev/null || true
  ip6tables -D INPUT -i "$BRIDGE" -j REJECT 2>/dev/null || true
  iptables -F "$CHAIN" 2>/dev/null || true
  iptables -X "$CHAIN" 2>/dev/null || true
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
After=docker.service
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
  apply) apply ;;
  install) install_unit ;;
  remove) remove ;;
  *) echo "usage: $0 apply|install|remove" >&2; exit 2 ;;
esac
