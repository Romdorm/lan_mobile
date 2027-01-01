package ru.lanwebcam.app

import android.app.DownloadManager
import android.content.Context
import android.net.Uri
import android.os.Bundle
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import ru.lanwebcam.app.databinding.ActivityFileShareBinding

class FileShareActivity : AppCompatActivity() {

    private lateinit var binding: ActivityFileShareBinding
    private var filePathCallback: ValueCallback<Array<Uri>>? = null

    private val fileChooserLauncher = registerForActivityResult(
        ActivityResultContracts.GetMultipleContents(),
    ) { uris ->
        filePathCallback?.onReceiveValue(uris?.toTypedArray())
        filePathCallback = null
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        binding = ActivityFileShareBinding.inflate(layoutInflater)
        setContentView(binding.root)

        binding.webView.settings.javaScriptEnabled = true
        binding.webView.settings.domStorageEnabled = true
        binding.webView.webViewClient = WebViewClient()
        binding.webView.webChromeClient = object : WebChromeClient() {
            override fun onShowFileChooser(
                webView: WebView?,
                filePathCallback: ValueCallback<Array<Uri>>?,
                fileChooserParams: FileChooserParams?,
            ): Boolean {
                this@FileShareActivity.filePathCallback = filePathCallback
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

        binding.btnOpen.setOnClickListener {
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

        val initial = intent.getStringExtra(EXTRA_URL)
        if (!initial.isNullOrBlank()) {
            binding.etServerUrl.setText(initial)
            binding.webView.loadUrl(initial)
            saveLastServerUrl(initial)
        } else {
            getLastServerUrl()?.let { url ->
                binding.etServerUrl.setText(url)
                binding.webView.loadUrl(url)
            }
        }
    }

    private fun getLastServerUrl(): String? =
        getSharedPreferences("files", Context.MODE_PRIVATE).getString("last_url", null)

    private fun saveLastServerUrl(url: String) {
        getSharedPreferences("files", Context.MODE_PRIVATE).edit().putString("last_url", url).apply()
    }

    override fun onBackPressed() {
        if (binding.webView.canGoBack()) {
            binding.webView.goBack()
        } else {
            super.onBackPressed()
        }
    }

    companion object {
        const val EXTRA_URL = "extra_url"
    }
}
