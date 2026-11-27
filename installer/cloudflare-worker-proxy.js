/**
 * 有盼（YouPan）应用内更新 Cloudflare Worker 反向代理脚本
 * ---------------------------------------------------------
 * 用途：
 *   为国内用户稳定加速 GitHub Release 检查与安装包下载，同时通过边缘缓存避免
 *   GitHub 匿名 API 的每小时 60 次限流。
 *
 * 安全限制：
 *   仅转发仓库 chguidong/PetTools_Installer_Release 的最新 Release 元数据与
 *   .exe / .exe.sha256 下载请求，其他路径一律返回 403，防止被滥用为开放代理。
 *
 * 部署步骤：
 *   1. 登录 Cloudflare Dashboard -> Workers & Pages -> 创建 Worker，粘贴本文件保存并部署。
 *   2. 在 Worker 的「设置 -> 域和路由」绑定自己的自定义域名（例如 https://update.yourdomain.com），
 *      国内直连建议绑定自定义域名，不要长期使用默认 *.workers.dev。
 *   3. 将绑定好的域名填到 AppUpdateService.cs 中的 UpdateProxyBaseUrl 常量即可。
 */

const REPO_OWNER = "chguidong";
const REPO_NAME = "PetTools_Installer_Release";
const LATEST_API_URL = `https://api.github.com/repos/${REPO_OWNER}/${REPO_NAME}/releases/latest`;
const DOWNLOAD_PREFIX = `https://github.com/${REPO_OWNER}/${REPO_NAME}/releases/download/`;

export default {
  async fetch(request) {
    if (request.method !== "GET" && request.method !== "HEAD") {
      return new Response("Method Not Allowed", { status: 405 });
    }

    const url = new URL(request.url);
    const path = url.pathname;

    // 1. Release 元数据接口：GET /api/latest（边缘缓存 5 分钟，规避 GitHub 匿名限流）
    if (path === "/api/latest") {
      const upstream = await fetch(LATEST_API_URL, {
        method: request.method,
        headers: {
          "User-Agent": "YouPan-Update-Proxy/1.0",
          "Accept": "application/vnd.github+json",
        },
        cf: {
          cacheEverything: true,
          cacheTtlByStatus: { "200-299": 120, "404": 10, "500-599": 0 },
        },
      });

      const headers = new Headers(upstream.headers);
      headers.set("Cache-Control", "public, max-age=120");
      headers.set("X-YouPan-Proxy", "cf-worker");
      return new Response(upstream.body, {
        status: upstream.status,
        headers,
      });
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
