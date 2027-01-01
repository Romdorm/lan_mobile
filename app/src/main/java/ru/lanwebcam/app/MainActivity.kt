package ru.lanwebcam.app

import android.Manifest
import android.content.ActivityNotFoundException
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.wifi.WifiManager
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.graphics.Color
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings
import android.view.Surface
import android.view.View
import android.app.DownloadManager
import java.net.URL
import java.net.HttpURLConnection
import org.json.JSONObject
import androidx.appcompat.app.AlertDialog
import androidx.core.content.FileProvider
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebView
import android.webkit.WebViewClient
import com.google.android.material.tabs.TabLayout
import android.widget.Toast
import androidx.activity.SystemBarStyle
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.camera.core.CameraSelector
import androidx.camera.core.Preview
import androidx.core.content.ContextCompat
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.isVisible
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.flow.collect
import kotlinx.coroutines.launch
import ru.lanwebcam.app.databinding.ActivityMainBinding

class MainActivity : AppCompatActivity() {

    private lateinit var binding: ActivityMainBinding
    private var cameraPermissionGranted = false
    private var attachedPreview: Preview? = null
    private var rendering = false
    private var uiStarted = false
    private var filePathCallback: ValueCallback<Array<Uri>>? = null
    private var pendingInstallFile: java.io.File? = null
    private val installPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult(),
    ) {
        val f = pendingInstallFile
        pendingInstallFile = null
        if (f != null && packageManager.canRequestPackageInstalls()) {
            installApk(f)
        } else {
            Toast.makeText(this, "Разрешите установку из неизвестных источников", Toast.LENGTH_LONG).show()
        }
    }
    private val fileChooserLauncher = registerForActivityResult(
        ActivityResultContracts.GetMultipleContents(),
    ) { uris ->
        filePathCallback?.onReceiveValue(uris?.toTypedArray())
        filePathCallback = null
    }

    private val screenReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            updatePreviewVisibility()
        }
    }

    private val permissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { result ->
        val granted = result[Manifest.permission.CAMERA] == true
        cameraPermissionGranted = granted
        if (granted) {
            AppPreferences.setWantsStreaming(this, true)
            startWebcam()
        } else {
            render(WebcamStateHolder.state.value)
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
        )
        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        ViewCompat.setOnApplyWindowInsetsListener(binding.root) { view, windowInsets ->
            val bars = windowInsets.getInsets(
                WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout(),
            )
            view.setPadding(bars.left, bars.top, bars.right, bars.bottom)
            windowInsets
        }

        setupListeners()
        setupFilesTab()
        checkForUpdate()

        cameraPermissionGranted = hasCameraPermission()
        WebcamStateHolder.setIdleSettings(
            AppPreferences.quality(this),
            AppPreferences.facing(this),
        )
        render(WebcamStateHolder.state.value)

        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.STARTED) {
                WebcamStateHolder.state.collect { state -> render(state) }
            }
        }

        if (cameraPermissionGranted) {
            if (AppPreferences.wantsStreaming(this) && !WebcamStateHolder.state.value.isActive) {
                startWebcam()
            }
        } else {
            requestCameraPermission()
        }
    }

    override fun onStart() {
        super.onStart()
        uiStarted = true
        ContextCompat.registerReceiver(
            this,
            screenReceiver,
            IntentFilter().apply {
                addAction(Intent.ACTION_SCREEN_ON)
                addAction(Intent.ACTION_SCREEN_OFF)
            },
            ContextCompat.RECEIVER_NOT_EXPORTED,
        )
        updatePreviewVisibility()
    }

    override fun onStop() {
        uiStarted = false
        try {
            unregisterReceiver(screenReceiver)
        } catch (_: IllegalArgumentException) {
        }
        updatePreviewVisibility()
        super.onStop()
    }

    override fun onResume() {
        super.onResume()
        val hadPermission = cameraPermissionGranted
        cameraPermissionGranted = hasCameraPermission()
        if (cameraPermissionGranted && !hadPermission) {
            AppPreferences.setWantsStreaming(this, true)
            startWebcam()
        }
        render(WebcamStateHolder.state.value)
        binding.previewView.post { syncRotationIfActive() }
    }

    private fun setupListeners() {
        binding.btnToggleStream.setOnClickListener {
            if (!cameraPermissionGranted) {
                requestCameraPermission()
                return@setOnClickListener
            }
            if (WebcamStateHolder.state.value.isActive) {
                AppPreferences.setWantsStreaming(this, false)
                WebcamService.stop(this)
            } else {
                AppPreferences.setWantsStreaming(this, true)
                startWebcam()
            }
        }

        binding.btnSwitchCamera.setOnClickListener {
            if (!cameraPermissionGranted) return@setOnClickListener
            val current = WebcamStateHolder.state.value
            val next = if (current.lensFacing == CameraSelector.LENS_FACING_FRONT) {
                CameraSelector.LENS_FACING_BACK
            } else {
                CameraSelector.LENS_FACING_FRONT
            }
            AppPreferences.setFacing(this, next)
            if (current.isActive) {
                WebcamService.switchCamera(this)
            } else {
                WebcamStateHolder.update { it.copy(lensFacing = next) }
            }
        }

        binding.qualityGroup.addOnButtonCheckedListener { _, checkedId, isChecked ->
            if (!isChecked || rendering) return@addOnButtonCheckedListener
            val next = when (checkedId) {
                R.id.btnSd -> StreamQuality.SD
                R.id.btnHd -> StreamQuality.HD
                R.id.btnMax -> StreamQuality.MAX
                else -> return@addOnButtonCheckedListener
            }
            val current = WebcamStateHolder.state.value
            if (next == current.quality) return@addOnButtonCheckedListener
            AppPreferences.setQuality(this, next)
            if (current.isActive) {
                WebcamService.setQuality(this, next)
            } else {
                WebcamStateHolder.update { it.copy(quality = next) }
            }
        }

        binding.btnCopy.setOnClickListener {
            val url = WebcamStateHolder.state.value.urls.firstOrNull() ?: return@setOnClickListener
            val clipboard = getSystemService(ClipboardManager::class.java)
            clipboard?.setPrimaryClip(ClipData.newPlainText(getString(R.string.clipboard_label), url))
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) {
                Toast.makeText(this, R.string.address_copied, Toast.LENGTH_SHORT).show()
            }
        }

        binding.btnCopyEmbed.setOnClickListener {
            val url = WebcamStateHolder.state.value.urls.firstOrNull() ?: return@setOnClickListener
            val clipboard = getSystemService(ClipboardManager::class.java)
            clipboard?.setPrimaryClip(
                ClipData.newPlainText(getString(R.string.embed_clipboard_label), embedAddress(url)),
            )
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) {
                Toast.makeText(this, R.string.embed_address_copied, Toast.LENGTH_SHORT).show()
            }
        }

        binding.btnOpen.setOnClickListener {
            val url = WebcamStateHolder.state.value.urls.firstOrNull() ?: return@setOnClickListener
            try {
                startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)))
            } catch (_: ActivityNotFoundException) {
                Toast.makeText(this, R.string.browser_not_found, Toast.LENGTH_SHORT).show()
            }
        }
    }

    private fun render(state: WebcamState) {
        rendering = true
        try {
            val permitted = cameraPermissionGranted
            val active = state.isActive && permitted
            val streaming = state.phase == StreamPhase.STREAMING && permitted
            val failed = state.phase == StreamPhase.ERROR

            val preview = state.preview
            if (preview !== attachedPreview) {
                attachedPreview = preview
                // PreviewView exposes its surface provider; the camera Preview consumes it.
                // When preview is null the overlay covers the old surface.
                preview?.setSurfaceProvider(binding.previewView.surfaceProvider)
            }

            // PreviewView mirrors the front camera. Flip it back so the local
            // preview matches the JPEG that other devices receive.
            val targetScaleX = if (state.lensFacing == CameraSelector.LENS_FACING_FRONT) -1f else 1f
            if (binding.previewView.scaleX != targetScaleX) {
                binding.previewView.scaleX = targetScaleX
            }

            renderStatus(state, permitted)
            renderPreviewOverlay(state, permitted)
            renderAddress(state, active, permitted, failed)
            renderControls(state, active, permitted, failed)
        } finally {
            rendering = false
        }
    }

    private fun renderStatus(state: WebcamState, permitted: Boolean) {
        val textRes: Int
        val backgroundRes: Int
        val foregroundRes: Int
        when {
            !permitted -> {
                textRes = R.string.status_no_permission
                backgroundRes = R.color.status_idle_bg
                foregroundRes = R.color.status_idle_text
            }

            state.phase == StreamPhase.STREAMING -> {
                textRes = R.string.status_streaming
                backgroundRes = R.color.status_live_bg
                foregroundRes = R.color.status_live_text
            }

            state.phase == StreamPhase.STARTING -> {
                textRes = R.string.status_starting
                backgroundRes = R.color.status_start_bg
                foregroundRes = R.color.status_start_text
            }

            state.phase == StreamPhase.ERROR -> {
                textRes = R.string.status_error
                backgroundRes = R.color.status_error_bg
                foregroundRes = R.color.status_error_text
            }

            else -> {
                textRes = R.string.status_idle
                backgroundRes = R.color.status_idle_bg
                foregroundRes = R.color.status_idle_text
            }
        }
        val foreground = color(foregroundRes)
        binding.tvStatus.setText(textRes)
        binding.tvStatus.setTextColor(foreground)
        binding.statusDot.backgroundTintList = ColorStateList.valueOf(foreground)
        binding.statusPill.backgroundTintList = ColorStateList.valueOf(color(backgroundRes))
    }

    private fun renderPreviewOverlay(state: WebcamState, permitted: Boolean) {
        val titleRes: Int?
        val subtitleRes: Int
        val showProgress: Boolean
        when {
            !permitted -> {
                titleRes = R.string.preview_no_permission_title
                subtitleRes = R.string.preview_no_permission_subtitle
                showProgress = false
            }

            state.phase == StreamPhase.STARTING -> {
                titleRes = R.string.preview_starting_title
                subtitleRes = R.string.preview_starting_subtitle
                showProgress = true
            }

            state.phase == StreamPhase.STREAMING -> {
                titleRes = null
                subtitleRes = 0
                showProgress = false
            }

            state.phase == StreamPhase.ERROR -> {
                titleRes = R.string.preview_error_title
                subtitleRes = R.string.preview_error_fallback
                showProgress = false
            }

            else -> {
                titleRes = R.string.preview_off_title
                subtitleRes = R.string.preview_off_subtitle
                showProgress = false
            }
        }

        binding.previewOverlay.isVisible = titleRes != null
        if (titleRes != null) {
            binding.tvPreviewTitle.setText(titleRes)
            binding.tvPreviewSubtitle.text = when {
                state.phase == StreamPhase.ERROR && permitted -> {
                    state.error ?: getString(R.string.preview_error_fallback)
                }

                else -> getString(subtitleRes)
            }
            binding.progressStart.isVisible = showProgress
            binding.ivPreviewIcon.isVisible = !showProgress
        }

        val showMetrics = permitted && state.phase == StreamPhase.STREAMING &&
            state.width > 0 && state.height > 0
        binding.tvMetrics.isVisible = showMetrics
        if (showMetrics) {
            binding.tvMetrics.text = getString(
                R.string.metrics_format,
                state.width,
                state.height,
                state.fps,
            )
        }

        val showClients = permitted && state.phase == StreamPhase.STREAMING
        binding.tvClients.isVisible = showClients
        if (showClients) {
            binding.tvClients.text = getString(R.string.clients_format, state.clients)
        }
    }

    private fun renderAddress(
        state: WebcamState,
        active: Boolean,
        permitted: Boolean,
        failed: Boolean,
    ) {
        val primaryUrl = if (active) state.urls.firstOrNull() else null
        val hasUrl = primaryUrl != null

        when {
            !permitted -> {
                binding.tvUrl.setText(R.string.url_placeholder)
                binding.tvUrl.setTextColor(color(R.color.text_muted))
                binding.tvUrlHint.setText(R.string.url_hint_no_permission)
            }

            active && primaryUrl != null -> {
                binding.tvUrl.text = primaryUrl
                binding.tvUrl.setTextColor(color(R.color.accent))
                binding.tvUrlHint.setText(R.string.url_hint_active)
            }

            active -> {
                binding.tvUrl.setText(R.string.url_no_network)
                binding.tvUrl.setTextColor(color(R.color.text_muted))
                binding.tvUrlHint.setText(R.string.url_hint_no_network)
            }

            else -> {
                binding.tvUrl.setText(R.string.url_placeholder)
                binding.tvUrl.setTextColor(color(R.color.text_muted))
                binding.tvUrlHint.setText(
                    if (failed) R.string.url_hint_error else R.string.url_hint_idle,
                )
            }
        }

        val extraUrls = if (active) state.urls.drop(1) else emptyList()
        binding.tvExtraUrls.isVisible = extraUrls.isNotEmpty()
        if (extraUrls.isNotEmpty()) {
            binding.tvExtraUrls.text = getString(
                R.string.extra_urls_format,
                extraUrls.joinToString("\n"),
            )
        }

        binding.btnCopy.isEnabled = hasUrl
        binding.btnCopy.alpha = if (hasUrl) 1f else DISABLED_ALPHA
        binding.btnOpen.isEnabled = hasUrl
        binding.btnOpen.alpha = if (hasUrl) 1f else DISABLED_ALPHA
        binding.btnCopyEmbed.isEnabled = hasUrl
        binding.btnCopyEmbed.alpha = if (hasUrl) 1f else DISABLED_ALPHA
    }

    private fun renderControls(
        state: WebcamState,
        active: Boolean,
        permitted: Boolean,
        failed: Boolean,
    ) {
        val qualityButton = when (state.quality) {
            StreamQuality.SD -> R.id.btnSd
            StreamQuality.HD -> R.id.btnHd
            StreamQuality.MAX -> R.id.btnMax
        }
        if (binding.qualityGroup.checkedButtonId != qualityButton) {
            binding.qualityGroup.check(qualityButton)
        }
        binding.btnSd.isEnabled = permitted
        binding.btnHd.isEnabled = permitted
        binding.btnMax.isEnabled = permitted
        binding.qualityGroup.alpha = if (permitted) 1f else DISABLED_ALPHA
        binding.tvQualityHint.isVisible = permitted && state.quality == StreamQuality.MAX

        binding.btnSwitchCamera.setText(
            if (state.lensFacing == CameraSelector.LENS_FACING_FRONT) {
                R.string.camera_front_button
            } else {
                R.string.camera_back_button
            },
        )
        binding.btnSwitchCamera.isEnabled = permitted
        binding.btnSwitchCamera.alpha = if (permitted) 1f else DISABLED_ALPHA

        val textRes: Int
        val iconRes: Int
        val backgroundRes: Int
        val foregroundRes: Int
        when {
            !permitted -> {
                textRes = R.string.grant_camera
                iconRes = R.drawable.ic_videocam
                backgroundRes = R.color.accent
                foregroundRes = R.color.on_accent
            }

            active -> {
                textRes = R.string.stop_stream
                iconRes = R.drawable.ic_stop
                backgroundRes = R.color.stop_bg
                foregroundRes = R.color.stop_text
            }

            else -> {
                textRes = if (failed) R.string.retry_stream else R.string.start_stream
                iconRes = R.drawable.ic_play
                backgroundRes = R.color.accent
                foregroundRes = R.color.on_accent
            }
        }
        val foreground = color(foregroundRes)
        binding.btnToggleStream.setText(textRes)
        binding.btnToggleStream.setIconResource(iconRes)
        binding.btnToggleStream.backgroundTintList = ColorStateList.valueOf(color(backgroundRes))
        binding.btnToggleStream.setTextColor(foreground)
        binding.btnToggleStream.iconTint = ColorStateList.valueOf(foreground)
    }

    private fun setupFilesTab() {
        binding.rootScroll.visibility = View.VISIBLE
        binding.filesPanel.visibility = View.GONE

        binding.tabLayout.addOnTabSelectedListener(object : TabLayout.OnTabSelectedListener {
            override fun onTabSelected(tab: TabLayout.Tab?) {
                if (tab?.position == 0) {
                    binding.rootScroll.visibility = View.VISIBLE
                    binding.filesPanel.visibility = View.GONE
                } else {
                    binding.rootScroll.visibility = View.GONE
                    binding.filesPanel.visibility = View.VISIBLE
                }
            }

            override fun onTabUnselected(tab: TabLayout.Tab?) {}
            override fun onTabReselected(tab: TabLayout.Tab?) {}
        })

        binding.webView.settings.javaScriptEnabled = true
        binding.webView.settings.domStorageEnabled = true
        binding.webView.webViewClient = WebViewClient()
        binding.webView.webChromeClient = object : WebChromeClient() {
            override fun onShowFileChooser(
                webView: WebView?,
                filePathCallback: ValueCallback<Array<Uri>>?,
                fileChooserParams: FileChooserParams?,
            ): Boolean {
                this@MainActivity.filePathCallback = filePathCallback
                fileChooserLauncher.launch("*/*")
                return true
            }
        }
        binding.webView.setDownloadListener { url, _, _, _, _ ->
            try {
                val request = DownloadManager.Request(Uri.parse(url))
                request.setNotificationVisibility(
                    DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED,
                )
                val name = Uri.parse(url).lastPathSegment ?: "file"
                request.setDestinationInExternalPublicDir(
                    android.os.Environment.DIRECTORY_DOWNLOADS,
                    name,
                )
                val dm = getSystemService(Context.DOWNLOAD_SERVICE) as DownloadManager
                dm.enqueue(request)
                Toast.makeText(this, "Загрузка начата", Toast.LENGTH_SHORT).show()
            } catch (e: Exception) {
                Toast.makeText(this, "Не удалось скачать: ${e.message}", Toast.LENGTH_SHORT).show()
            }
        }
        getLastServerUrl()?.let { binding.etServerUrl.setText(it) }

        binding.btnOpenUrl.setOnClickListener {
            val raw = binding.etServerUrl.text.toString().trim()
            if (raw.isEmpty()) {
                Toast.makeText(this, "Введите адрес сервера", Toast.LENGTH_SHORT).show()
                return@setOnClickListener
            }
            val url = if (raw.startsWith("http://") || raw.startsWith("https://")) {
                raw
            } else {
                "http://$raw"
            }
            binding.webView.loadUrl(url)
            saveLastServerUrl(url)
        }
        binding.btnScan.setOnClickListener {
            scanForServers()
        }
    }

    private fun getWifiIpAddress(): String? {
        return try {
            val wifi = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
            val ip = wifi.connectionInfo.ipAddress
            if (ip == 0) null else String.format(
                "%d.%d.%d.%d",
                ip and 0xff,
                (ip shr 8) and 0xff,
                (ip shr 16) and 0xff,
                (ip shr 24) and 0xff,
            )
        } catch (e: Exception) {
            null
        }
    }

    private fun getLastServerUrl(): String? =
        getSharedPreferences("files", Context.MODE_PRIVATE).getString("last_url", null)

    private fun saveLastServerUrl(url: String) {
        getSharedPreferences("files", Context.MODE_PRIVATE).edit().putString("last_url", url).apply()
    }

    private fun scanForServers() {
        lifecycleScope.launch(Dispatchers.IO) {
            val ip = getWifiIpAddress()
            if (ip == null) {
                withContext(Dispatchers.Main) {
                    Toast.makeText(this@MainActivity, "Нет подключения к Wi-Fi", Toast.LENGTH_SHORT).show()
                }
                return@launch
            }
            val prefix = ip.substringBeforeLast(".")
            val cancelled = java.util.concurrent.atomic.AtomicBoolean(false)
            val sem = Semaphore(64)
            var result: String? = null
            result = scanOnePort(prefix, ip, 8080, 150, sem, cancelled)
            if (result == null && !cancelled.get()) {
                for (port in 8081..8090) {
                    result = scanOnePort(prefix, ip, port, 150, sem, cancelled)
                    if (result != null) break
                }
            }
            withContext(Dispatchers.Main) {
                if (result != null) {
                    binding.etServerUrl.setText(result)
                    Toast.makeText(this@MainActivity, "Найдено: $result", Toast.LENGTH_SHORT).show()
                } else {
                    Toast.makeText(this@MainActivity, "Серверы не найдены", Toast.LENGTH_SHORT).show()
                }
            }
        }
    }

    private suspend fun scanOnePort(
        prefix: String,
        ownIp: String,
        port: Int,
        timeout: Int,
        sem: Semaphore,
        cancelled: java.util.concurrent.atomic.AtomicBoolean,
    ): String? = kotlinx.coroutines.coroutineScope {
        val jobs = (1..254).map { i ->
            async {
                if (cancelled.get()) return@async null
                val target = "$prefix.$i"
                if (target == ownIp) return@async null
                sem.withPermit {
                    if (cancelled.get()) return@withPermit null
                    try {
                        val conn = URL("http://$target:$port/status").openConnection() as HttpURLConnection
                        conn.connectTimeout = timeout
                        conn.readTimeout = timeout
                        if (conn.responseCode == 200) {
                            val text = conn.inputStream.bufferedReader().use { it.readText() }
                            if (text.contains("\"state\"") || text.contains("\"port\"")) {
                                cancelled.set(true)
                                "http://$target:$port"
                            } else null
                        } else null
                    } catch (e: Exception) {
                        null
                    }
                }
            }
        }
        for (j in jobs) {
            val r = j.await()
            if (r != null) {
                cancelled.set(true)
                jobs.forEach { it.cancel() }
                return@coroutineScope r
            }
        }
        null
    }

    override fun onBackPressed() {
        if (binding.filesPanel.visibility == View.VISIBLE && binding.webView.canGoBack()) {
            binding.webView.goBack()
        } else {
            super.onBackPressed()
        }
    }

    private fun checkForUpdate() {
        lifecycleScope.launch(Dispatchers.IO) {
            try {
                val conn = URL("https://api.github.com/repos/Romdorm/lan_mobile/releases/latest").openConnection() as HttpURLConnection
                conn.requestMethod = "GET"
                conn.setRequestProperty("Accept", "application/vnd.github+json")
                conn.connectTimeout = 10000
                conn.readTimeout = 10000
                if (conn.responseCode != 200) return@launch
                val text = conn.inputStream.bufferedReader().use { it.readText() }
                val json = JSONObject(text)
                val tagName = json.optString("tag_name").trim().trimStart('v', 'V')
                val assets = json.optJSONArray("assets")
                var apkUrl: String? = null
                if (assets != null) {
                    for (i in 0 until assets.length()) {
                        val a = assets.getJSONObject(i)
                        if (a.optString("name").endsWith(".apk")) {
                            apkUrl = a.optString("browser_download_url")
                            break
                        }
                    }
                }
                if (apkUrl == null || !isNewer(tagName, BuildConfig.VERSION_NAME)) return@launch
                withContext(Dispatchers.Main) { showUpdateDialog(tagName, apkUrl) }
            } catch (_: Exception) {
            }
        }
    }

    private fun isNewer(remote: String, current: String): Boolean {
        val r = remote.split(".").map { it.toIntOrNull() ?: 0 }
        val c = current.split(".").map { it.toIntOrNull() ?: 0 }
        val n = maxOf(r.size, c.size)
        for (i in 0 until n) {
            val rv = r.getOrElse(i) { 0 }
            val cv = c.getOrElse(i) { 0 }
            if (rv != cv) return rv > cv
        }
        return false
    }

    private fun showUpdateDialog(version: String, apkUrl: String) {
        AlertDialog.Builder(this)
            .setTitle("Доступно обновление")
            .setMessage("Версия $version. Скачать и установить?")
            .setPositiveButton("Обновить") { _, _ -> downloadAndInstall(apkUrl) }
            .setNegativeButton("Позже", null)
            .show()
    }

    private fun downloadAndInstall(apkUrl: String) {
        lifecycleScope.launch(Dispatchers.IO) {
            try {
                val dir = getExternalFilesDir("updates") ?: filesDir
                dir.mkdirs()
                val file = java.io.File(dir, "update.apk")
                if (file.exists()) file.delete()
                val conn = URL(apkUrl).openConnection() as HttpURLConnection
                conn.connectTimeout = 15000
                conn.readTimeout = 30000
                conn.inputStream.use { input ->
                    file.outputStream().use { output -> input.copyTo(output) }
                }
                withContext(Dispatchers.Main) { installApk(file) }
            } catch (e: Exception) {
                withContext(Dispatchers.Main) {
                    Toast.makeText(this@MainActivity, "Ошибка скачивания: ${e.message}", Toast.LENGTH_LONG).show()
                }
            }
        }
    }

    private fun installApk(file: java.io.File) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !packageManager.canRequestPackageInstalls()) {
            pendingInstallFile = file
            val intent = Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:$packageName"))
            installPermissionLauncher.launch(intent)
            return
        }
        try {
            val uri = FileProvider.getUriForFile(this, "${packageName}.fileprovider", file)
            val intent = Intent(Intent.ACTION_VIEW).apply {
                setDataAndType(uri, "application/vnd.android.package-archive")
                addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            startActivity(intent)
        } catch (e: Exception) {
            Toast.makeText(this, "Не удалось установить: ${e.message}", Toast.LENGTH_LONG).show()
        }
    }

    private fun startWebcam() {
        ContextCompat.startForegroundService(
            this,
            WebcamService.startIntent(this, currentDisplayRotation()),
        )
    }

    private fun syncRotationIfActive() {
        if (!WebcamStateHolder.state.value.isActive) return
        val rotation = binding.previewView.display?.rotation ?: currentDisplayRotation()
        if (rotation != WebcamStateHolder.state.value.rotation) {
            WebcamService.updateRotation(this, rotation)
        }
    }

    private fun currentDisplayRotation(): Int {
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            display?.rotation ?: Surface.ROTATION_0
        } else {
            @Suppress("DEPRECATION")
            windowManager.defaultDisplay.rotation
        }
    }

    private fun updatePreviewVisibility() {
        val interactive = getSystemService(PowerManager::class.java)?.isInteractive ?: true
        PreviewVisibility.setWanted(uiStarted && interactive)
    }

    private fun embedAddress(baseUrl: String): String = baseUrl.trimEnd('/') + "/embed"

    private fun hasCameraPermission(): Boolean =
        ContextCompat.checkSelfPermission(this, Manifest.permission.CAMERA) ==
            PackageManager.PERMISSION_GRANTED

    private fun requestCameraPermission() {
        val uiPrefs = getSharedPreferences(UI_PREFS, MODE_PRIVATE)
        val askedBefore = uiPrefs.getBoolean(KEY_CAMERA_ASKED, false)
        if (askedBefore && !shouldShowRequestPermissionRationale(Manifest.permission.CAMERA)) {
            openAppSettings()
            return
        }

        uiPrefs.edit().putBoolean(KEY_CAMERA_ASKED, true).apply()
        val permissions = mutableListOf(Manifest.permission.CAMERA)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            permissions += Manifest.permission.POST_NOTIFICATIONS
        }
        permissionLauncher.launch(permissions.toTypedArray())
    }

    private fun openAppSettings() {
        try {
            startActivity(
                Intent(
                    Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                    Uri.fromParts("package", packageName, null),
                ),
            )
        } catch (_: ActivityNotFoundException) {
            Toast.makeText(this, R.string.settings_not_found, Toast.LENGTH_SHORT).show()
        }
    }

    private fun color(resourceId: Int): Int = ContextCompat.getColor(this, resourceId)

    companion object {
        private const val UI_PREFS = "lan_webcam_ui"
        private const val KEY_CAMERA_ASKED = "camera_permission_asked"
        private const val DISABLED_ALPHA = 0.4f
    }
}
