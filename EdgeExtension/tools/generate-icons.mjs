import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { runBrowserHtml } from "./browser.mjs";

const sizes = [16, 32, 48, 128];
const sources = ["feed", "extension"].map(name => ({
    name, sizes: name === "extension" ? [...sizes, 300] : sizes,
    data: readFileSync(new URL(`../icons/${name}.svg`, import.meta.url)).toString("base64")
}));
const feedSvg = readFileSync(new URL("../icons/feed.svg", import.meta.url), "utf8");
if (!feedSvg.includes('color="#dc5f0a"')) throw new Error("The toolbar SVG must declare its orange root color.");
sources.push({ name: "feed-inactive", sizes, data: Buffer.from(feedSvg.replace('color="#dc5f0a"', 'color="#808080"')).toString("base64") });
const output = runBrowserHtml(`<!doctype html>
<meta charset="utf-8">
<pre id="icons"></pre>
<script>
    (async () => {
        const icons = {};
        for (const source of ${JSON.stringify(sources)}) {
            const image = new Image();
            image.src = "data:image/svg+xml;base64," + source.data;
            await image.decode();
            for (const size of source.sizes) {
                const canvas = document.createElement("canvas");
                canvas.width = canvas.height = size;
                const context = canvas.getContext("2d");
                if (!context) throw new Error("Canvas rendering is unavailable.");
                context.drawImage(image, 0, 0, size, size);
                icons[source.name + "-" + size] = canvas.toDataURL("image/png").split(",")[1];
            }
        }
        document.getElementById("icons").textContent = JSON.stringify(icons);
    })().catch(error => {
        document.getElementById("icons").textContent = JSON.stringify({ error: error.message });
    });
</script>`).match(/<pre id="icons">([^<]+)<\/pre>/)?.[1];
if (!output) throw new Error("Edge did not return rendered icons.");
const icons = JSON.parse(output);
if (icons.error) throw new Error("Could not render extension icons: " + icons.error);
mkdirSync(new URL("../icons/", import.meta.url), { recursive: true });
for (const { name, sizes } of sources) {
    for (const size of sizes) {
        const icon = icons[`${name}-${size}`];
        if (typeof icon !== "string") {
            throw new Error(`Edge did not render the ${size}-pixel ${name} icon.`);
        }
        writeFileSync(new URL(`../icons/${name}-${size}.png`, import.meta.url), Buffer.from(icon, "base64"));
    }
}
console.log("Generated extension branding and active/inactive RSS toolbar icons.");
