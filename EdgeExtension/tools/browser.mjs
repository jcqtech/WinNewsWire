import { spawnSync } from "node:child_process";
import { existsSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

export function runBrowserHtml(html, files = {}) {
    const browser = process.env.EDGE_BINARY ?? [
        process.env["ProgramFiles(x86)"], process.env.ProgramFiles, process.env.LOCALAPPDATA
    ].filter(Boolean).map(root => join(root, "Microsoft", "Edge", "Application", "msedge.exe")).find(existsSync);
    if (!browser || !existsSync(browser)) {
        throw new Error("Microsoft Edge was not found. Set EDGE_BINARY to its executable path.");
    }
    const temporary = mkdtempSync(join(tmpdir(), "winnewswire-extension-check-"));
    try {
        const page = join(temporary, "check.html");
        writeFileSync(page, html);
        for (const [name, contents] of Object.entries(files)) {
            writeFileSync(join(temporary, name), contents);
        }
        // Never reuse the user's running browser, profile, or extensions.
        const result = spawnSync(browser, [
            "--headless", "--disable-gpu", "--no-first-run", "--no-default-browser-check",
            "--disable-background-networking", "--disable-extensions",
            `--user-data-dir=${join(temporary, "profile")}`,
            "--dump-dom", "--virtual-time-budget=2000", pathToFileURL(page).href
        ], { encoding: "utf8", timeout: 60000, windowsHide: true });
        if (result.error) throw result.error;
        if (result.status !== 0) throw new Error(`Edge rendering failed (${result.status}): ${result.stderr}`);
        return result.stdout;
    } finally {
        rmSync(temporary, { recursive: true, force: true, maxRetries: 10 });
    }
}
