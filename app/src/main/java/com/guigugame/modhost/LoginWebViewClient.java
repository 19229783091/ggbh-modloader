package com.guigugame.modhost;

import android.graphics.Bitmap;
import android.net.http.SslError;
import android.util.Log;
import android.webkit.SslErrorHandler;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebView;
import android.webkit.WebViewClient;

import java.io.ByteArrayInputStream;
import java.util.Collections;

public final class LoginWebViewClient extends WebViewClient {
    private final WebViewClient original;

    public LoginWebViewClient(WebViewClient original) {
        this.original = original;
    }

    private static void blocked() {
        Log.w("ModBridgePrivacy", "Login navigation blocked by origin policy");
    }

    @Override
    public boolean shouldOverrideUrlLoading(WebView view, String url) {
        if (!LoginUrlPolicy.canNavigate(url)) {
            blocked();
            return true;
        }
        return original.shouldOverrideUrlLoading(view, url);
    }

    @Override
    public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
        return shouldOverrideUrlLoading(view, request.getUrl().toString());
    }

    @Override
    public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
        if (request.isForMainFrame()
                && !LoginUrlPolicy.isLoginPage(request.getUrl().toString())) {
            blocked();
            return new WebResourceResponse("text/plain", "UTF-8", 403, "Blocked",
                    Collections.emptyMap(), new ByteArrayInputStream(new byte[0]));
        }
        return original.shouldInterceptRequest(view, request);
    }

    @Override
    public void onPageStarted(WebView view, String url, Bitmap favicon) {
        if ("about:blank".equals(url)) return;
        if (!LoginUrlPolicy.isLoginPage(url)) {
            view.stopLoading();
            view.removeJavascriptInterface("urlResource");
            blocked();
            return;
        }
        original.onPageStarted(view, url, favicon);
    }

    @Override
    public void onPageFinished(WebView view, String url) {
        if (LoginUrlPolicy.isLoginPage(url)) {
            original.onPageFinished(view, url);
        }
    }

    @Override
    public void onLoadResource(WebView view, String url) {
        original.onLoadResource(view, url);
    }

    @Override
    public void onReceivedError(WebView view, int errorCode, String description, String failingUrl) {
        original.onReceivedError(view, errorCode, description, failingUrl);
    }

    @Override
    public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
        original.onReceivedError(view, request, error);
    }

    @Override
    public void onReceivedSslError(WebView view, SslErrorHandler handler, SslError error) {
        handler.cancel();
        Log.w("ModBridgePrivacy", "Login TLS certificate rejected");
    }
}
