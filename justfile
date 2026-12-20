# Publish linux-arm64 and sync it to an AYN Thor. Usage: just thor-armada 192.168.1.26
thor-armada ip='192.168.1.26':
    scripts/thor-armada.sh {{ip}}
