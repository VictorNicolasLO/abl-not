package io.github.ablnot.camera

import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.NetworkInterface
import java.net.SocketTimeoutException

/** Finds abl-not PCs on the Wi-Fi: broadcasts "ABLNOT?" (UDP 8766) and collects the "ABLNOT1 <port> <name>" answers. */
object Discovery {
    const val PORT = 8766

    /** Returns "ip:port" -> PC name. Blocks for about [timeoutMs]; call from a worker thread. */
    fun find(timeoutMs: Int = 2000): Map<String, String> {
        val found = LinkedHashMap<String, String>()
        var sock: DatagramSocket? = null
        try {
            sock = DatagramSocket()
            sock.broadcast = true
            sock.soTimeout = 250
            val msg = "ABLNOT?".toByteArray()
            val targets = LinkedHashSet<String>()
            targets.add("255.255.255.255")
            val nis = NetworkInterface.getNetworkInterfaces()
            if (nis != null) {
                for (ni in java.util.Collections.list(nis)) {
                    if (!ni.isUp || ni.isLoopback) continue
                    for (ia in ni.interfaceAddresses) {
                        val b = ia.broadcast ?: continue
                        targets.add(b.hostAddress ?: continue)
                    }
                }
            }
            val end = System.currentTimeMillis() + timeoutMs
            var lastSend = 0L
            while (System.currentTimeMillis() < end) {
                val now = System.currentTimeMillis()
                if (now - lastSend > 500) {
                    for (t in targets) {
                        try { sock.send(DatagramPacket(msg, msg.size, InetAddress.getByName(t), PORT)) } catch (_: Exception) {}
                    }
                    lastSend = now
                }
                try {
                    val buf = ByteArray(256)
                    val p = DatagramPacket(buf, buf.size)
                    sock.receive(p)
                    val s = String(p.data, 0, p.length)
                    if (s.startsWith("ABLNOT1")) {
                        val parts = s.split(" ", limit = 3)
                        if (parts.size >= 2) found[p.address.hostAddress + ":" + parts[1]] = if (parts.size > 2) parts[2] else ""
                    }
                } catch (_: SocketTimeoutException) {}
            }
        } catch (_: Exception) {
        } finally {
            sock?.close()
        }
        return found
    }
}
