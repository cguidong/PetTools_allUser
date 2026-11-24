/**
 * 有盼（YouPan）应用内更新 Deno Deploy 反向代理脚本
 * ---------------------------------------------------------
 * 适用场景：使用 DigitalPlat 免费域名（如 youpan.qd.je），无需修改 NS，
 * 仅在 DigitalPlat DNS 添加 CNAME 记录即可绑定自定义域名并自动签发 HTTPS 证书。
 *
 * 路由与 AppUpdateService.cs 完全一致：
 *   GET /api/latest                 -> GitHub 最新 Release 元数据（内存缓存 5 分钟）
 *   GET /download/<tag>/<filename>  -> 流式转发 .exe / .exe.sha256
 */

const REPO_OWNER = "chguidong";
const REPO_NAME = "PetTools_Installer_Release";
const LATEST_API_URL = `https://api.github.com/repos/${REPO_OWNER}/${REPO_NAME}/releases/latest`;
const DOWNLOAD_PREFIX = `https://github.com/${REPO_OWNER}/${REPO_NAME}/releases/download/`;

let cachedJson: string | null = null;
let cachedAt = 0;
const CACHE_TTL_MS = 5 * 60 * 1000;

Deno.serve(async (request: Request): Promise<Response> => {
  if (request.method !== "GET" && request.method !== "HEAD") {
    return new Response("Method Not Allowed", { status: 405 });
  }

  const { pathname } = new URL(request.url);

  // 1. Release 元数据接口：GET /api/latest（5 分钟内存缓存）
  if (pathname === "/api/latest") {
    const now = Date.now();
    if (cachedJson && now - cachedAt < CACHE_TTL_MS) {
      return new Response(request.method === "HEAD" ? null : cachedJson, {
        status: 200,
        headers: {
          "Content-Type": "application/json; charset=utf-8",
          "Cache-Control": "public, max-age=300",
          "X-YouPan-Proxy": "deno-deploy-cache",
        },
      });
    }

    const upstream = await fetch(LATEST_API_URL, {
      method: "GET",
      headers: {
        "User-Agent": "YouPan-Update-Proxy/1.0",
        "Accept": "application/vnd.github+json",
      },
    });

    const bodyText = await upstream.text();
    if (upstream.ok) {
      cachedJson = bodyText;
      cachedAt = now;
    }

    return new Response(request.method === "HEAD" ? null : bodyText, {
      status: upstream.status,
      headers: {
        "Content-Type": "application/json; charset=utf-8",
        "Cache-Control": "public, max-age=300",
        "X-YouPan-Proxy": "deno-deploy",
      },
    });
  }

  // 2. 安装包与校验文件流式下载：GET /download/<tag>/<filename>
  if (pathname.startsWith("/download/")) {
    const rest = pathname.slice("/download/".length);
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

    const headers = new Headers();
    for (const h of ["content-type", "content-length", "content-disposition", "etag", "last-modified"]) {
      const val = upstream.headers.get(h);
      if (val) headers.set(h, val);
    }
    headers.set("X-YouPan-Proxy", "deno-deploy");
    return new Response(upstream.body, {
      status: upstream.status,
      headers,
    });
  }

  return new Response("Forbidden", { status: 403 });
});
