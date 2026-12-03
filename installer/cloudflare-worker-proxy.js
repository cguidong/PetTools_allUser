/**
 * 有盼（YouPan）应用内更新 Cloudflare Worker 反向代理脚本
 * ---------------------------------------------------------
 * 用途：
 *   为国内用户稳定加速 GitHub Release 检查与安装包下载，并通过边缘缓存 +
 *   网页跳转兜底彻底规避 GitHub 匿名 API 的每小时 60 次 403 限流。
 *
 * 安全限制：
 *   仅转发仓库 chguidong/PetTools_Installer_Release 的最新 Release 元数据与
 *   .exe / .exe.sha256 下载请求，其他路径一律返回 403，防止被滥用为开放代理。
 *
 * 可选环境变量（Cloudflare Worker -> 设置 -> 变量和机密）：
 *   GITHUB_TOKEN：只读权限（Public Repositories Read-only）的 GitHub Token，
 *   配置后可将 API 限流从 60 次/小时提升至 5000 次/小时。
 */

const REPO_OWNER = "chguidong";
const REPO_NAME = "PetTools_Installer_Release";
const LATEST_API_URL = `https://api.github.com/repos/${REPO_OWNER}/${REPO_NAME}/releases/latest`;
const LATEST_WEB_URL = `https://github.com/${REPO_OWNER}/${REPO_NAME}/releases/latest`;
const RELEASES_ATOM_URL = `https://github.com/${REPO_OWNER}/${REPO_NAME}/releases.atom`;

function htmlToPlainNotes(raw) {
  if (!raw) return "";
  const decoded = raw
    .replace(/&lt;/g, "<")
    .replace(/&gt;/g, ">")
    .replace(/&quot;/g, '"')
    .replace(/&#39;|&apos;/g, "'")
    .replace(/&nbsp;/g, " ")
    .replace(/&amp;/g, "&");
  return decoded
    .replace(/<li[^>]*>/gi, "\n- ")
    .replace(/<(?:br|\/p|\/div|\/li|\/h[1-6])\s*\/?>/gi, "\n")
    .replace(/<[^>]+>/g, "")
    .replace(/\r/g, "")
    .replace(/[ \t]+\n/g, "\n")
    .replace(/\n{3,}/g, "\n\n")
    .trim();
}

async function fetchNotesFromAtom(tag) {
  try {
    const atomResp = await fetch(RELEASES_ATOM_URL, {
      headers: { "User-Agent": "YouPan-Update-Proxy/1.0", Accept: "application/atom+xml, application/xml" },
    });
    if (!atomResp.ok) return { body: "", publishedAt: "" };
    const xml = await atomResp.text();
    const entries = xml.match(/<entry>[\s\S]*?<\/entry>/gi) || [];
    const encodedTag = encodeURIComponent(tag);
    for (const entry of entries) {
      if (!entry.includes(`/releases/tag/${encodedTag}`) && !entry.includes(`/releases/tag/${tag}`) && !entry.includes(`>${tag}<`)) {
        continue;
      }
      const contentMatch = entry.match(/<content[^>]*>([\s\S]*?)<\/content>/i);
      const updatedMatch = entry.match(/<updated>([^<]+)<\/updated>/i);
      const body = contentMatch ? htmlToPlainNotes(contentMatch[1]) : "";
      const publishedAt = updatedMatch ? updatedMatch[1].trim() : "";
      return { body, publishedAt };
    }
  } catch {
    // 忽略 atom 抓取失败，不影响主更新流程
  }
  return { body: "", publishedAt: "" };
}
const DOWNLOAD_PREFIX = `https://github.com/${REPO_OWNER}/${REPO_NAME}/releases/download/`;

export default {
  async fetch(request, env, ctx) {
    if (request.method !== "GET" && request.method !== "HEAD") {
      return new Response("Method Not Allowed", { status: 405 });
    }

    const url = new URL(request.url);
    const path = url.pathname;

    // 1. Release 元数据接口：GET / HEAD /api/latest（5 分钟边缘缓存 + 403 自动网页兜底）
    if (path === "/api/latest") {
      const cache = caches.default;
      const cacheKey = new Request(url.toString(), { method: "GET" });
      let cached = await cache.match(cacheKey);
      if (cached) {
        if (request.method === "HEAD") {
          return new Response(null, { status: cached.status, headers: cached.headers });
        }
        return cached;
      }

      const apiHeaders = {
        "User-Agent": "YouPan-Update-Proxy/1.0",
        "Accept": "application/vnd.github+json",
      };
      if (env && env.GITHUB_TOKEN) {
        apiHeaders["Authorization"] = `Bearer ${env.GITHUB_TOKEN}`;
      }

      let upstreamStatus = 502;
      let jsonText = null;
      try {
        const apiResp = await fetch(LATEST_API_URL, { headers: apiHeaders });
        upstreamStatus = apiResp.status;
        if (apiResp.ok) {
          jsonText = await apiResp.text();
        }
      } catch {
        upstreamStatus = 502;
      }

      // GitHub API 触发 403 限流或异常时，改走无配额限制的 Releases 网页 302 跳转
      if (!jsonText) {
        try {
          const webResp = await fetch(LATEST_WEB_URL, {
            method: "HEAD",
            redirect: "manual",
            headers: { "User-Agent": "YouPan-Update-Proxy/1.0" },
          });
          const loc = webResp.headers.get("location") || "";
          const m = loc.match(/\/releases\/tag\/([^/?#]+)/i);
          if (m) {
            const tag = decodeURIComponent(m[1]);
            const ver = tag.replace(/^v/i, "");
            const exeName = `YouPan-Setup-${ver}-x64.exe`;
            const shaName = `${exeName}.sha256`;
            const base = `${DOWNLOAD_PREFIX}${encodeURIComponent(tag)}`;
            const atomMeta = await fetchNotesFromAtom(tag);
            jsonText = JSON.stringify({
              tag_name: tag,
              draft: false,
              prerelease: false,
              body: atomMeta.body,
              published_at: atomMeta.publishedAt,
              assets: [
                { name: exeName, browser_download_url: `${base}/${exeName}`, size: 0 },
                { name: shaName, browser_download_url: `${base}/${shaName}`, size: 0 },
              ],
            });
          }
        } catch {
          // 忽略回退异常，走下方统一错误返回
        }
      }

      if (!jsonText) {
        return new Response("Upstream rate limited or unavailable", {
          status: upstreamStatus || 502,
          headers: { "X-YouPan-Proxy": "cf-worker" },
        });
      }

      const resp = new Response(jsonText, {
        status: 200,
        headers: {
          "Content-Type": "application/json; charset=utf-8",
          "Cache-Control": "public, max-age=300",
          "Access-Control-Allow-Origin": "*",
          "X-YouPan-Proxy": "cf-worker",
        },
      });
      if (ctx && typeof ctx.waitUntil === "function") {
        ctx.waitUntil(cache.put(cacheKey, resp.clone()));
      } else {
        await cache.put(cacheKey, resp.clone());
      }
      if (request.method === "HEAD") {
        return new Response(null, { status: 200, headers: resp.headers });
      }
      return resp;
    }

    // 2. 安装包与校验文件下载：GET /download/<tag>/<filename>
    if (path.startsWith("/download/")) {
      const rest = path.slice("/download/".length);
      const segments = rest.split("/").filter(Boolean);
      if (segments.length !== 2) {
        return new Response("Forbidden", { status: 403 });
      }
      const [tag, filename] = segments;
      const decodedName = decodeURIComponent(filename);
      const allowedFile =
        decodedName.endsWith(".exe") || decodedName.endsWith(".exe.sha256");
      if (!allowedFile || tag.includes("..") || decodedName.includes("..")) {
        return new Response("Forbidden", { status: 403 });
      }

      const targetUrl = `${DOWNLOAD_PREFIX}${encodeURIComponent(decodeURIComponent(tag))}/${encodeURIComponent(decodedName)}`;
      const upstream = await fetch(targetUrl, {
        method: request.method,
        redirect: "follow",
        headers: {
          "User-Agent": "YouPan-Update-Proxy/1.0",
        },
      });

      const headers = new Headers(upstream.headers);
      headers.set("X-YouPan-Proxy", "cf-worker");
      return new Response(upstream.body, {
        status: upstream.status,
        headers,
      });
    }

    return new Response("Forbidden", { status: 403 });
  },
};
