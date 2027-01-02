package ru.lanwebcam.app

import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.BufferedReader
import java.io.IOException
import java.io.InputStreamReader
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketException
import java.nio.charset.StandardCharsets
import java.util.Locale
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

/**
 * Small HTTP server for the local network.
 *
 * Endpoints:
 *   GET /               HTML preview page
 *   GET /embed          clean full-frame page for OBS Browser Source
 *   GET /stream         endless MJPEG stream (multipart/x-mixed-replace)
 *   GET /snapshot.jpg   newest frame
 *   GET /status         JSON status
 */
class MjpegServer(
    private val frameHub: FrameHub,
    private val viewerHtml: ByteArray,
    private val embedHtml: ByteArray,
    private val statusJson: () -> String,
    private val portRange: IntRange = 8080..8090,
) {
    private val running = AtomicBoolean(false)
    private val activeStreams = AtomicInteger(0)
    private val clients = ConcurrentHashMap<Socket, Long>()

    @Volatile
    private var serverSocket: ServerSocket? = null

    @Volatile
    private var acceptThread: Thread? = null

    @Volatile
    private var clientExecutor: ExecutorService? = null

    @Volatile
    private var watchdog: ScheduledExecutorService? = null

    val boundPort: Int
        get() = serverSocket?.localPort ?: -1

    fun clientCount(): Int = activeStreams.get()

    /**
     * Binds the first free port from [portRange] and starts accepting clients.
     * @return the actual bound port.
     */
    @Synchronized
    @Throws(IOException::class)
    fun start(): Int {
        if (running.get()) return boundPort

        var bound: ServerSocket? = null
        var lastFailure: IOException? = null
        for (port in portRange) {
            val candidate = ServerSocket()
            try {
                candidate.reuseAddress = true
                candidate.bind(InetSocketAddress("0.0.0.0", port), 50)
                bound = candidate
                break
            } catch (e: IOException) {
                lastFailure = e
                try {
                    candidate.close()
                } catch (_: IOException) {
                }
            }
        }
        val socket = bound ?: throw IOException(
            "нет свободного порта в диапазоне ${portRange.first}–${portRange.last}",
            lastFailure,
        )

        serverSocket = socket
        running.set(true)
        clientExecutor = Executors.newCachedThreadPool { runnable ->
            Thread(runnable, "lanwebcam-client").apply { isDaemon = true }
        }
        watchdog = Executors.newSingleThreadScheduledExecutor { runnable ->
            Thread(runnable, "lanwebcam-watchdog").apply { isDaemon = true }
        }.also { executor ->
            executor.scheduleAtFixedRate({ closeStalledClients() }, 3, 2, TimeUnit.SECONDS)
        }
        acceptThread = Thread({ acceptLoop(socket) }, "lanwebcam-accept").apply {
            isDaemon = true
            start()
        }
        return socket.localPort
    }

    @Synchronized
    fun stop() {
        running.set(false)
        try {
            serverSocket?.close()
        } catch (_: IOException) {
        }
        serverSocket = null

        // Closing a socket unblocks any thread stuck in read or write.
        clients.keys.forEach { closeQuietly(it) }
        clients.clear()

        acceptThread?.interrupt()
        acceptThread = null
        watchdog?.shutdownNow()
        watchdog = null
        clientExecutor?.shutdownNow()
        clientExecutor = null
        activeStreams.set(0)
    }

    private fun acceptLoop(socket: ServerSocket) {
        while (running.get()) {
            val client = try {
                socket.accept()
            } catch (e: SocketException) {
                if (!running.get()) break
                continue
            } catch (_: IOException) {
                if (!running.get()) break
                continue
            }

            if (!running.get()) {
                closeQuietly(client)
                break
            }
            try {
                clientExecutor?.execute { handleClient(client) } ?: closeQuietly(client)
            } catch (_: Exception) {
                closeQuietly(client)
            }
        }
    }

    private fun handleClient(socket: Socket) {
        try {
            socket.soTimeout = REQUEST_TIMEOUT_MS
            socket.tcpNoDelay = true
            val reader = BufferedReader(
                InputStreamReader(BufferedInputStream(socket.getInputStream()), StandardCharsets.ISO_8859_1),
            )

            val requestLine = reader.readLine() ?: return
            if (requestLine.length > MAX_LINE_LENGTH) {
                sendText(socket, 414, "URI Too Long")
                return
            }
            var headerCount = 0
            while (true) {
                val header = reader.readLine() ?: break
                if (header.isEmpty()) break
                headerCount += 1
                if (headerCount > MAX_HEADER_COUNT || header.length > MAX_LINE_LENGTH) {
                    sendText(socket, 431, "Request Header Fields Too Large")
                    return
                }
            }

            val parts = requestLine.trim().split(WHITESPACE, limit = 3)
            if (parts.size < 2) {
                sendText(socket, 400, "Bad Request")
                return
            }
            val method = parts[0].uppercase(Locale.ROOT)
            val path = parts[1].substringBefore('?').ifEmpty { "/" }

            when {
                method == "OPTIONS" -> sendEmpty(
                    socket,
                    204,
                    "Allow: GET, HEAD, OPTIONS\r\n" +
                        "Access-Control-Allow-Methods: GET, HEAD, OPTIONS\r\n" +
                        "Access-Control-Allow-Headers: *\r\n",
                )

                method != "GET" && method != "HEAD" -> sendText(
                    socket,
                    405,
                    "Method Not Allowed",
                    "Allow: GET, HEAD, OPTIONS\r\n",
                )

                path == "/" || path == "/index.html" -> sendBytes(
                    socket, 200, "text/html; charset=utf-8", viewerHtml, method == "HEAD",
                )

                path == "/embed" -> sendBytes(
                    socket, 200, "text/html; charset=utf-8", embedHtml, method == "HEAD",
                )

                path == "/stream" || path == "/video" || path == "/mjpeg" -> {
                    if (method == "HEAD") {
                        sendText(socket, 405, "Method Not Allowed", "Allow: GET, OPTIONS\r\n")
                    } else {
                        streamFrames(socket)
                    }
                }

                path == "/snapshot.jpg" || path == "/snapshot" -> {
                    val frame = frameHub.latestFrame()
                    if (frame == null) {
                        sendText(socket, 503, "No frame yet", "Retry-After: 1\r\n")
                    } else {
                        sendBytes(socket, 200, "image/jpeg", frame.data, method == "HEAD")
                    }
                }

                path == "/status" || path == "/health" -> {
                    val json = statusJson().toByteArray(StandardCharsets.UTF_8)
                    sendBytes(socket, 200, "application/json; charset=utf-8", json, method == "HEAD")
                }

                path == "/favicon.ico" -> sendEmpty(socket, 204, "")

                else -> sendText(socket, 404, "Not Found")
            }
        } catch (_: IOException) {
            // Client disconnected, timed out, or the server is stopping.
        } finally {
            closeQuietly(socket)
        }
    }

    private fun streamFrames(socket: Socket) {
        val output = BufferedOutputStream(socket.getOutputStream(), 32 * 1024)
        // Map value: 0 means no write in progress. A non-zero value is the
        // start time of the current write and is used by the stall watchdog.
        clients[socket] = 0L
        activeStreams.incrementAndGet()
        var lastSequence = -1L
        try {
            val responseHeaders = "HTTP/1.1 200 OK\r\n" +
                "Connection: close\r\n" +
                "Cache-Control: no-store, no-cache, must-revalidate, max-age=0\r\n" +
                "Pragma: no-cache\r\n" +
                "Access-Control-Allow-Origin: *\r\n" +
                "Content-Type: multipart/x-mixed-replace; boundary=$BOUNDARY\r\n" +
                "\r\n"
            clients[socket] = System.nanoTime()
            output.write(responseHeaders.toByteArray(StandardCharsets.ISO_8859_1))
            output.flush()
            clients[socket] = 0L

            while (running.get()) {
                // Waiting for a new frame is not a stall. Do not close the
                // client while the camera is starting or paused.
                val frame = frameHub.awaitFrame(lastSequence, 1000L) ?: continue
                lastSequence = frame.sequence
                val partHeader = "--$BOUNDARY\r\n" +
                    "Content-Type: image/jpeg\r\n" +
                    "Content-Length: ${frame.data.size}\r\n" +
                    "X-Frame-Id: ${frame.sequence}\r\n" +
                    "\r\n"
                clients[socket] = System.nanoTime()
                output.write(partHeader.toByteArray(StandardCharsets.ISO_8859_1))
                output.write(frame.data)
                output.write(CRLF)
                output.flush()
                clients[socket] = 0L
            }
        } catch (_: IOException) {
            // Client went away or stop() closed the socket.
        } finally {
            activeStreams.updateAndGet { current -> (current - 1).coerceAtLeast(0) }
            clients.remove(socket)
            closeQuietly(socket)
        }
    }

    private fun closeStalledClients() {
        if (!running.get()) return
        val now = System.nanoTime()
        for ((socket, writeStartedNanos) in clients) {
            // Only a write that has been blocked for too long is a stall.
            if (writeStartedNanos == 0L) continue
            if (now - writeStartedNanos > STALL_TIMEOUT_NANOS) {
                clients.remove(socket)
                closeQuietly(socket)
            }
        }
    }

    private fun sendBytes(
        socket: Socket,
        code: Int,
        contentType: String,
        body: ByteArray,
        headOnly: Boolean,
    ) {
        val header = buildString {
            append("HTTP/1.1 ").append(code).append(' ').append(reason(code)).append("\r\n")
            append("Content-Type: ").append(contentType).append("\r\n")
            append("Content-Length: ").append(body.size).append("\r\n")
            append("Cache-Control: no-store, no-cache, must-revalidate, max-age=0\r\n")
            append("Pragma: no-cache\r\n")
            append("Access-Control-Allow-Origin: *\r\n")
            append("X-Content-Type-Options: nosniff\r\n")
            append("Connection: close\r\n\r\n")
        }
        val output = socket.getOutputStream()
        output.write(header.toByteArray(StandardCharsets.ISO_8859_1))
        if (!headOnly) output.write(body)
        output.flush()
    }

    private fun sendEmpty(socket: Socket, code: Int, extraHeaders: String) {
        val header = "HTTP/1.1 $code ${reason(code)}\r\n" +
            extraHeaders +
            "Content-Length: 0\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n"
        val output = socket.getOutputStream()
        output.write(header.toByteArray(StandardCharsets.ISO_8859_1))
        output.flush()
    }

    private fun sendText(socket: Socket, code: Int, message: String, extraHeaders: String = "") {
        val body = "$message\n".toByteArray(StandardCharsets.UTF_8)
        val header = "HTTP/1.1 $code ${reason(code)}\r\n" +
            "Content-Type: text/plain; charset=utf-8\r\n" +
            "Content-Length: ${body.size}\r\n" +
            extraHeaders +
            "Access-Control-Allow-Origin: *\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n"
        val output = socket.getOutputStream()
        output.write(header.toByteArray(StandardCharsets.ISO_8859_1))
        output.write(body)
        output.flush()
    }

    private fun reason(code: Int): String = when (code) {
        200 -> "OK"
        204 -> "No Content"
        400 -> "Bad Request"
        404 -> "Not Found"
        405 -> "Method Not Allowed"
        414 -> "URI Too Long"
        431 -> "Request Header Fields Too Large"
        503 -> "Service Unavailable"
        else -> "Error"
    }

    private fun closeQuietly(socket: Socket) {
        try {
            socket.close()
        } catch (_: IOException) {
        }
    }

    companion object {
        const val BOUNDARY = "LanWebcamFrame"
        private const val REQUEST_TIMEOUT_MS = 10_000
        private const val MAX_LINE_LENGTH = 8 * 1024
        private const val MAX_HEADER_COUNT = 100
        private const val STALL_TIMEOUT_NANOS = 15_000_000_000L
        private val CRLF = "\r\n".toByteArray(StandardCharsets.ISO_8859_1)
        private val WHITESPACE = Regex("\\s+")
    }
}
