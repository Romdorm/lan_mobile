package ru.lanwebcam.app

import java.net.Inet4Address
import java.net.NetworkInterface

/** Finds private IPv4 addresses that other devices in the local network can reach. */
object LanAddress {
    data class Entry(val interfaceName: String, val address: String)

    fun find(): List<Entry> {
        val result = mutableListOf<Entry>()
        try {
            val interfaces = NetworkInterface.getNetworkInterfaces() ?: return emptyList()
            while (interfaces.hasMoreElements()) {
                val nif = interfaces.nextElement()
                try {
                    val name = nif.name.lowercase()
                    if (!nif.isUp || nif.isLoopback || nif.isVirtual) continue
                    if (isCellularOrTunnel(name)) continue

                    val addresses = nif.inetAddresses
                    while (addresses.hasMoreElements()) {
                        val address = addresses.nextElement()
                        if (address is Inet4Address &&
                            !address.isLoopbackAddress &&
                            !address.isLinkLocalAddress &&
                            address.isSiteLocalAddress
                        ) {
                            val host = address.hostAddress ?: continue
                            result += Entry(name, host)
                        }
                    }
                } catch (_: Exception) {
                    // One broken interface must not hide the others.
                }
            }
        } catch (_: Exception) {
            return emptyList()
        }
        return result
            .distinctBy { it.interfaceName to it.address }
            .sortedWith(compareBy({ interfacePriority(it.interfaceName) }, { it.address }))
    }

    fun urls(port: Int): List<String> = find().map { "http://${it.address}:$port" }

    private fun isCellularOrTunnel(name: String): Boolean =
        CELLULAR_PREFIXES.any { name.startsWith(it) } || name.startsWith("tun") || name.startsWith("tap")

    private fun interfacePriority(name: String): Int = when {
        name.startsWith("wlan") -> 0
        name.startsWith("wifi") -> 1
        name.startsWith("eth") -> 2
        name.startsWith("swlan") || name.startsWith("softap") || name.startsWith("ap") -> 3
        name.startsWith("p2p") -> 4
        else -> 5
    }

    private val CELLULAR_PREFIXES = listOf("rmnet", "ccmni", "pdp", "dummy", "clat", "v4-")
}
