namespace PictureMobver.App.Features.Gallery;

/// <summary>
/// Site-specific JavaScript used by the shared WebView capture presenter. The scripts are
/// kept verbatim per site; only the host-side orchestration is shared.
/// </summary>
internal static class WebCaptureScripts
{
    public const string XCapture = """
        (() => {
            const seen = window.__pictureMobverSeenPosts || (window.__pictureMobverSeenPosts = new Set());
            const captured = [];
            for (const article of document.querySelectorAll('article')) {
                const anchors = Array.from(article.querySelectorAll('a[href*="/status/"]'))
                    .filter(anchor => anchor.closest('article') === article);
                const statusHref = anchors[0]?.getAttribute('href') || '';
                const statusMatch = statusHref.match(/\/status\/(\d+)/);
                if (!statusMatch || seen.has(statusMatch[1])) continue;

                const isQuoted = !!article.parentElement?.closest('article');
                const userText = article.querySelector('[data-testid="User-Name"]')?.innerText || '';
                const author = userText.match(/@[A-Za-z0-9_]+/)?.[0] || '';
                const text = article.querySelector('[data-testid="tweetText"]')?.innerText || '';
                // X changes its internal test IDs frequently. Scan all images owned by this
                // article instead of relying exclusively on [data-testid="tweetPhoto"].
                const mediaUrls = Array.from(article.querySelectorAll('img'))
                    .filter(image => image.closest('article') === article)
                    .flatMap(image => [image.currentSrc, image.src, image.getAttribute('srcset') || ''])
                    .flatMap(value => value.split(',').map(part => part.trim().split(/\s+/)[0]))
                    .filter(url => url && /^https:\/\/pbs\.twimg\.com\/media\//i.test(url));
                const uniqueMedia = Array.from(new Set(mediaUrls));
                const postUrl = statusHref.startsWith('http') ? statusHref : 'https://x.com' + statusHref;
                seen.add(statusMatch[1]);
                captured.push({ tweetId: statusMatch[1], postUrl, author, text, isQuoted, mediaUrls: uniqueMedia });
            }
            if (captured.length && window.chrome?.webview?.postMessage)
                window.chrome.webview.postMessage(JSON.stringify(captured));
        })();
        """;

    public const string XCollector = """
        (() => {
            const seen = window.__pictureMobverSeenPosts || (window.__pictureMobverSeenPosts = new Set());
            let pending = [];
            let timer = null;
            let intervalMs = 1500;
            let batchSize = 10;
            let waiting = false;
            let stopped = true;
            let finished = false;
            let finishSent = false;
            let idleAtBottom = 0;

            const send = value => {
                if (window.chrome?.webview?.postMessage)
                    window.chrome.webview.postMessage(JSON.stringify(value));
            };

            const scan = () => {
                let added = 0;
                for (const article of document.querySelectorAll('article')) {
                    const anchors = Array.from(article.querySelectorAll('a[href*="/status/"]'))
                        .filter(anchor => anchor.closest('article') === article);
                    const statusHref = anchors[0]?.getAttribute('href') || '';
                    const match = statusHref.match(/\/status\/(\d+)/);
                    if (!match || seen.has(match[1])) continue;

                    const isQuoted = !!article.parentElement?.closest('article');
                    const userText = article.querySelector('[data-testid="User-Name"]')?.innerText || '';
                    const author = userText.match(/@[A-Za-z0-9_]+/)?.[0] || '';
                    const text = article.querySelector('[data-testid="tweetText"]')?.innerText || '';
                    // X changes its internal test IDs frequently. Scan all images owned by this
                    // article instead of relying exclusively on [data-testid="tweetPhoto"].
                    const mediaUrls = Array.from(article.querySelectorAll('img'))
                        .filter(image => image.closest('article') === article)
                        .flatMap(image => [image.currentSrc, image.src, image.getAttribute('srcset') || ''])
                        .flatMap(value => value.split(',').map(part => part.trim().split(/\s+/)[0]))
                        .filter(url => url && /^https:\/\/pbs\.twimg\.com\/media\//i.test(url));
                    seen.add(match[1]);
                    pending.push({
                        tweetId: match[1],
                        postUrl: statusHref.startsWith('http') ? statusHref : 'https://x.com' + statusHref,
                        author,
                        text,
                        isQuoted,
                        mediaUrls: Array.from(new Set(mediaUrls))
                    });
                    added++;
                }
                return added;
            };

            const notifyFinished = () => {
                if (finishSent) return;
                finishSent = true;
                send({ type: 'collector-finished' });
            };

            const flush = () => {
                if (waiting || pending.length === 0) return false;
                const batch = pending.splice(0, batchSize);
                waiting = true;
                send(batch);
                return true;
            };

            const step = () => {
                if (stopped || waiting || finished) return;
                const added = scan();
                if (pending.length >= batchSize) {
                    flush();
                    return;
                }

                const atBottom = window.scrollY + window.innerHeight >= document.documentElement.scrollHeight - 8;
                idleAtBottom = atBottom && added === 0 ? idleAtBottom + 1 : 0;
                if (idleAtBottom >= 8) {
                    finished = true;
                    if (!flush()) notifyFinished();
                    return;
                }

                window.scrollBy(0, Math.round(window.innerHeight * 0.65));
                timer = setTimeout(step, intervalMs);
            };

            window.__pictureMobverContinue = () => {
                if (stopped || !waiting) return;
                waiting = false;
                if (pending.length >= batchSize || (finished && pending.length > 0)) {
                    flush();
                    return;
                }
                if (finished) {
                    notifyFinished();
                    return;
                }
                step();
            };

            window.__pictureMobverStop = () => {
                stopped = true;
                if (timer) clearTimeout(timer);
                timer = null;
            };

            window.__pictureMobverStart = (interval, size) => {
                window.__pictureMobverStop?.();
                pending = [];
                intervalMs = Math.max(500, Math.min(5000, Number(interval) || 1500));
                batchSize = Math.max(1, Math.min(100, Number(size) || 10));
                waiting = false;
                stopped = false;
                finished = false;
                finishSent = false;
                idleAtBottom = 0;
                step();
            };
        })();
        """;

    public const string PinterestCapture = """
        (() => {
            const seen = window.__pictureMobverPinterestSeen || (window.__pictureMobverPinterestSeen = new Set());
            const captured = [];
            const mediaRank = url => /\/originals\//i.test(url) ? 10000 : Number(url.match(/\/(\d+)x\//i)?.[1] || 0);
            const anchors = Array.from(document.querySelectorAll('a[href*="/pin/"]'));
            for (const anchor of anchors) {
                const href = anchor.href || '';
                const match = href.match(/\/pin\/(\d+)/);
                if (!match || seen.has(match[1])) continue;
                const images = Array.from(anchor.querySelectorAll('img'));
                const mediaUrls = Array.from(new Set(images.flatMap(image =>
                    [image.currentSrc, image.src, image.getAttribute('srcset') || '']
                        .flatMap(value => value.split(',').map(part => part.trim().split(/\s+/)[0]))
                        .filter(url => url && /^https:\/\/i\.pinimg\.com\//i.test(url)))))
                    .sort((a, b) => mediaRank(b) - mediaRank(a));
                if (!mediaUrls.length) continue;
                seen.add(match[1]);
                captured.push({
                    pinId: match[1],
                    postUrl: href,
                    title: anchor.querySelector('[title]')?.getAttribute('title') || '',
                    description: images[0]?.alt || '',
                    mediaUrls
                });
            }
            if (captured.length && window.chrome?.webview?.postMessage)
                window.chrome.webview.postMessage(JSON.stringify(captured));
        })();
        """;

    public const string PinterestCollector = """
        (() => {
            window.__pictureMobverPinterestStop?.();
            const scan = () => {
                const seen = window.__pictureMobverPinterestSeen || (window.__pictureMobverPinterestSeen = new Set());
                const captured = [];
                const mediaRank = url => /\/originals\//i.test(url) ? 10000 : Number(url.match(/\/(\d+)x\//i)?.[1] || 0);
                for (const anchor of document.querySelectorAll('a[href*="/pin/"]')) {
                    const match = (anchor.href || '').match(/\/pin\/(\d+)/);
                    if (!match || seen.has(match[1])) continue;
                    const images = Array.from(anchor.querySelectorAll('img'));
                    const mediaUrls = Array.from(new Set(images.flatMap(image =>
                        [image.currentSrc, image.src, image.getAttribute('srcset') || '']
                            .flatMap(value => value.split(',').map(part => part.trim().split(/\s+/)[0]))
                            .filter(url => url && /^https:\/\/i\.pinimg\.com\//i.test(url)))))
                        .sort((a, b) => mediaRank(b) - mediaRank(a));
                    if (!mediaUrls.length) continue;
                    seen.add(match[1]);
                    captured.push({ pinId: match[1], postUrl: anchor.href,
                        title: anchor.querySelector('[title]')?.getAttribute('title') || '',
                        description: images[0]?.alt || '', mediaUrls });
                }
                if (captured.length && window.chrome?.webview?.postMessage) {
                    window.chrome.webview.postMessage(JSON.stringify(captured));
                    return captured.length;
                }
                return 0;
            };
            let idleAtBottom = 0;
            let waitingForHost = false;
            let stopped = false;
            const interval = Math.max(500, Math.min(5000, Number(window.__pictureMobverPinterestInterval) || 1500));
            let timer = null;
            const step = () => {
                if (stopped || waitingForHost) return;
                if (scan() > 0) {
                    waitingForHost = true;
                    return;
                }
                const atBottom = window.scrollY + window.innerHeight >= document.documentElement.scrollHeight - 8;
                idleAtBottom = atBottom ? idleAtBottom + 1 : 0;
                if (idleAtBottom >= 8) {
                    window.chrome?.webview?.postMessage(JSON.stringify({ type: 'collector-finished' }));
                    window.__pictureMobverPinterestStop?.();
                    return;
                }
                window.scrollBy(0, Math.round(window.innerHeight * 0.65));
                timer = setTimeout(step, interval);
            };
            window.__pictureMobverPinterestStop = () => {
                stopped = true;
                if (timer) clearTimeout(timer);
                timer = null;
            };
            window.__pictureMobverPinterestContinue = () => {
                if (stopped || !waitingForHost) return;
                waitingForHost = false;
                step();
            };
            window.__pictureMobverPinterestStart = value => {
                window.__pictureMobverPinterestStop?.();
                window.__pictureMobverPinterestInterval = value;
                idleAtBottom = 0;
                waitingForHost = false;
                stopped = false;
                step();
            };
            window.__pictureMobverPinterestStart(window.__pictureMobverPinterestInterval || 1500);
        })();
        """;

    public const string SiteCapture = """
        (async () => {
            const profile = window.__pictureMobverSiteProfile || 'zerochan';
            const root = profile === 'rule34' ? 'rule34.xxx' : 'zerochan.net';
            const seen = window.__pictureMobverSiteSeen || (window.__pictureMobverSiteSeen = new Set());
            const isSiteHost = host => host === root || host.endsWith('.' + root);
            const isMediaUrl = raw => {
                try {
                    const url = new URL(raw, location.href);
                    return url.protocol === 'https:' && isSiteHost(url.hostname) &&
                        /\.(jpe?g|png|webp|gif|avif)$/i.test(url.pathname);
                } catch { return false; }
            };
            const itemIdFrom = raw => {
                try {
                    const url = new URL(raw, location.href);
                    if (profile === 'zerochan')
                        return url.pathname.match(/^\/(\d+)\/?$/)?.[1] || null;
                    const page = url.searchParams.get('page')?.toLowerCase();
                    const section = url.searchParams.get('s')?.toLowerCase();
                    if (page === 'post' && section === 'view')
                        return url.searchParams.get('id') || null;
                    return url.pathname.match(/\/post\/show\/(\d+)/i)?.[1] || null;
                } catch { return null; }
            };
            const isRule34OriginalUrl = raw => {
                try {
                    const url = new URL(raw, location.href);
                    return isMediaUrl(url.href) &&
                        !/(^|\/)(thumbnails?|samples?)(\/|$)/i.test(url.pathname) &&
                        !/(^|[_-])(thumb|sample|preview)([_-]|\.)/i.test(url.pathname);
                } catch { return false; }
            };
            const resolveRule34Original = async (postUrl, itemId) => {
                try {
                    let page = document;
                    if (itemIdFrom(location.href) !== itemId) {
                        const response = await fetch(postUrl, {
                            method: 'GET', credentials: 'include', redirect: 'follow',
                            headers: { 'Accept': 'text/html' }
                        });
                        if (!response.ok) return null;
                        page = new DOMParser().parseFromString(await response.text(), 'text/html');
                    }
                    const mainImage = page.querySelector('img#image, img#main_image');
                    if (!mainImage) return null;
                    for (const candidate of [
                        mainImage.getAttribute('data-file-url'),
                        mainImage.getAttribute('data-original'),
                        mainImage.getAttribute('src'),
                        mainImage.getAttribute('data-src')
                    ]) {
                        if (candidate && isRule34OriginalUrl(candidate))
                            return new URL(candidate, postUrl).href;
                    }
                } catch { }
                return null;
            };
            const anchors = Array.from(document.querySelectorAll('a[href]'));
            const detailImage = profile === 'rule34'
                ? document.querySelector('#image, img#image, img#main_image')
                : document.querySelector('img#large, img#full, img[src*="static.zerochan.net"]');
            if (detailImage)
                anchors.push({ href: location.href, querySelectorAll: () => [detailImage], getAttribute: () => '', querySelector: () => null });

            const captured = [];
            for (const anchor of anchors) {
                const postUrl = anchor.href || location.href;
                const itemId = itemIdFrom(postUrl);
                if (!itemId || !/^\d{1,30}$/.test(itemId) || seen.has(itemId)) continue;
                const images = Array.from(anchor.querySelectorAll('img'));
                let mediaUrls;
                if (profile === 'rule34') {
                    const original = await resolveRule34Original(postUrl, itemId);
                    mediaUrls = original ? [original] : [];
                } else {
                    const urls = [];
                    for (const image of images) {
                        const values = [image.getAttribute('data-original'), image.getAttribute('data-file-url'),
                            image.getAttribute('data-src'), image.currentSrc, image.src, image.getAttribute('srcset') || ''];
                        for (const value of values) {
                            if (!value) continue;
                            for (const part of value.split(',')) {
                                const candidate = part.trim().split(/\s+/)[0];
                                if (candidate && isMediaUrl(candidate)) urls.push(new URL(candidate, location.href).href);
                            }
                        }
                    }
                    mediaUrls = Array.from(new Set(urls));
                }
                if (!mediaUrls.length) continue;
                seen.add(itemId);
                const tags = Array.from(document.querySelectorAll(
                    profile === 'rule34' ? '#tag-list a, .tag-list a, li.tag a' : '.tag-list a, #tags a'))
                    .map(node => (node.textContent || '').trim()).filter(Boolean).slice(0, 64);
                captured.push({
                    itemId, postUrl,
                    title: anchor.querySelector('img[title]')?.getAttribute('title') ||
                        images[0]?.getAttribute('title') || document.querySelector('h1')?.textContent || '',
                    description: images[0]?.alt || '', tags,
                    previewUrl: mediaUrls[0], mediaUrls
                });
            }
            if (captured.length && window.chrome?.webview?.postMessage)
                window.chrome.webview.postMessage(JSON.stringify(captured));
        })();
        """;

    public const string SiteCollector = """
        (() => {
            window.__pictureMobverSiteStop?.();
            const profile = window.__pictureMobverSiteProfile || 'zerochan';
            const root = profile === 'rule34' ? 'rule34.xxx' : 'zerochan.net';
            const seen = window.__pictureMobverSiteSeen || (window.__pictureMobverSiteSeen = new Set());
            const isSiteHost = host => host === root || host.endsWith('.' + root);
            const isMediaUrl = raw => {
                try {
                    const url = new URL(raw, location.href);
                    return url.protocol === 'https:' && isSiteHost(url.hostname) &&
                        /\.(jpe?g|png|webp|gif|avif)$/i.test(url.pathname);
                } catch { return false; }
            };
            const itemIdFrom = raw => {
                try {
                    const url = new URL(raw, location.href);
                    if (profile === 'zerochan')
                        return url.pathname.match(/^\/(\d+)\/?$/)?.[1] || null;
                    const page = url.searchParams.get('page')?.toLowerCase();
                    const section = url.searchParams.get('s')?.toLowerCase();
                    if (page === 'post' && section === 'view')
                        return url.searchParams.get('id') || null;
                    return url.pathname.match(/\/post\/show\/(\d+)/i)?.[1] || null;
                } catch { return null; }
            };
            const isRule34OriginalUrl = raw => {
                try {
                    const url = new URL(raw, location.href);
                    return isMediaUrl(url.href) &&
                        !/(^|\/)(thumbnails?|samples?)(\/|$)/i.test(url.pathname) &&
                        !/(^|[_-])(thumb|sample|preview)([_-]|\.)/i.test(url.pathname);
                } catch { return false; }
            };
            const resolveRule34Original = async (postUrl, itemId) => {
                try {
                    let page = document;
                    if (itemIdFrom(location.href) !== itemId) {
                        const response = await fetch(postUrl, {
                            method: 'GET', credentials: 'include', redirect: 'follow',
                            headers: { 'Accept': 'text/html' }
                        });
                        if (!response.ok) return null;
                        page = new DOMParser().parseFromString(await response.text(), 'text/html');
                    }
                    const mainImage = page.querySelector('img#image, img#main_image');
                    if (!mainImage) return null;
                    for (const candidate of [
                        mainImage.getAttribute('data-file-url'),
                        mainImage.getAttribute('data-original'),
                        mainImage.getAttribute('src'),
                        mainImage.getAttribute('data-src')
                    ]) {
                        if (candidate && isRule34OriginalUrl(candidate))
                            return new URL(candidate, postUrl).href;
                    }
                } catch { }
                return null;
            };
            const scan = async () => {
                const anchors = Array.from(document.querySelectorAll('a[href]'));
                const detailImage = profile === 'rule34'
                    ? document.querySelector('#image, img#image, img#main_image')
                    : document.querySelector('img#large, img#full, img[src*="static.zerochan.net"]');
                if (detailImage)
                    anchors.push({ href: location.href, querySelectorAll: () => [detailImage], getAttribute: () => '', querySelector: () => null });

                const captured = [];
                for (const anchor of anchors) {
                    const postUrl = anchor.href || location.href;
                    const itemId = itemIdFrom(postUrl);
                    if (!itemId || !/^\d{1,30}$/.test(itemId) || seen.has(itemId)) continue;
                    const images = Array.from(anchor.querySelectorAll('img'));
                    let mediaUrls;
                    if (profile === 'rule34') {
                        const original = await resolveRule34Original(postUrl, itemId);
                        mediaUrls = original ? [original] : [];
                    } else {
                        const urls = [];
                        for (const image of images) {
                            const values = [image.getAttribute('data-original'), image.getAttribute('data-file-url'),
                                image.getAttribute('data-src'), image.currentSrc, image.src, image.getAttribute('srcset') || ''];
                            for (const value of values) {
                                if (!value) continue;
                                for (const part of value.split(',')) {
                                    const candidate = part.trim().split(/\s+/)[0];
                                    if (candidate && isMediaUrl(candidate)) urls.push(new URL(candidate, location.href).href);
                                }
                            }
                        }
                        mediaUrls = Array.from(new Set(urls));
                    }
                    if (!mediaUrls.length) continue;
                    seen.add(itemId);
                    const tags = Array.from(document.querySelectorAll(
                        profile === 'rule34' ? '#tag-list a, .tag-list a, li.tag a' : '.tag-list a, #tags a'))
                        .map(node => (node.textContent || '').trim()).filter(Boolean).slice(0, 64);
                    captured.push({
                        itemId, postUrl,
                        title: anchor.querySelector('img[title]')?.getAttribute('title') ||
                            images[0]?.getAttribute('title') || document.querySelector('h1')?.textContent || '',
                        description: images[0]?.alt || '', tags,
                        previewUrl: mediaUrls[0], mediaUrls
                    });
                }
            if (captured.length && window.chrome?.webview?.postMessage) {
                    window.chrome.webview.postMessage(JSON.stringify(captured));
                    return captured.length;
                }
                return 0;
            };

            let idleAtBottom = 0;
            let waitingForHost = false;
            let stopped = false;
            let timer = null;
            const interval = Math.max(500, Math.min(5000,
                Number(window.__pictureMobverSiteInterval) || 1500));
            const step = async () => {
                if (stopped || waitingForHost) return;
                if (await scan() > 0) { waitingForHost = true; return; }
                const atBottom = window.scrollY + window.innerHeight >=
                    document.documentElement.scrollHeight - 8;
                idleAtBottom = atBottom ? idleAtBottom + 1 : 0;
                if (idleAtBottom >= 8) {
                    window.chrome?.webview?.postMessage(JSON.stringify({ type: 'collector-finished' }));
                    window.__pictureMobverSiteStop?.();
                    return;
                }
                window.scrollBy(0, Math.round(window.innerHeight * 0.65));
                timer = setTimeout(step, interval);
            };
            window.__pictureMobverSiteStop = () => {
                stopped = true;
                if (timer) clearTimeout(timer);
                timer = null;
            };
            window.__pictureMobverSiteContinue = () => {
                if (stopped || !waitingForHost) return;
                waitingForHost = false;
                step();
            };
            window.__pictureMobverSiteStart = value => {
                window.__pictureMobverSiteStop?.();
                window.__pictureMobverSiteInterval = value;
                idleAtBottom = 0;
                waitingForHost = false;
                stopped = false;
                step();
            };
            window.__pictureMobverSiteStart(window.__pictureMobverSiteInterval || 1500);
        })();
        """;

    public static string BuildXStartScript(int interval) =>
        "window.__pictureMobverStop?.();\n" +
        XCollector +
        "\nwindow.__pictureMobverStart?.(" + interval + ", 10);";

    public static string BuildPinterestStartScript(int interval) =>
        "window.__pictureMobverPinterestInterval = " + interval + ";\n" +
        PinterestCollector;

    public static string BuildSiteCaptureScript(string profileKey) =>
        "window.__pictureMobverSiteProfile = " + ToJavaScriptLiteral(profileKey) + ";\n" +
        SiteCapture;

    public static string BuildSiteStartScript(string profileKey, int interval) =>
        "window.__pictureMobverSiteProfile = " + ToJavaScriptLiteral(profileKey) + ";\n" +
        "window.__pictureMobverSiteInterval = " + interval + ";\n" +
        SiteCollector;

    private static string ToJavaScriptLiteral(string value) =>
        "'" + value.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
}
