#!/bin/sh
# tailscale falso para o teste: o arquivo "caso" escolhe a resposta
D="${CENTRALDOPC_TS_STATE:-/tmp/ts-falso}"; c=$(cat "$D/caso" 2>/dev/null || echo ok)
case "$c" in
ok) echo '{"Version":"1.78.1-t1234","BackendState":"Running","HaveNodeKey":true,"AuthURL":"","TailscaleIPs":["100.101.102.103","fd7a:115c:a1e0::1"],"Self":{"HostName":"fernandes","DNSName":"fernandes.tail1234.ts.net.","Online":true},"Health":[],"Peer":{"a":{"Online":true},"b":{"Online":false},"c":{"Online":true}}}';;
health) echo '{"Version":"1.78.1","BackendState":"Running","HaveNodeKey":true,"TailscaleIPs":["100.101.102.103"],"Self":{"HostName":"fernandes"},"Health":["Tailscale could not connect to the DERP server"],"Peer":{}}';;
login) echo '{"Version":"1.78.1","BackendState":"NeedsLogin","HaveNodeKey":false,"AuthURL":"https://login.tailscale.com/a/abc123","TailscaleIPs":null,"Self":{"HostName":"fernandes"},"Health":[]}';;
parado) echo '{"Version":"1.78.1","BackendState":"Stopped","HaveNodeKey":true,"TailscaleIPs":null,"Self":{"HostName":"fernandes"},"Health":["Tailscale is stopped."]}';;
daemon) echo "failed to connect to local tailscaled; it doesn't appear to be running (sudo systemctl start tailscaled ?)" >&2; exit 1;;
esac
