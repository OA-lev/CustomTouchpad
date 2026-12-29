import { defineConfig } from "vite";
import preact from "@preact/preset-vite";

export default defineConfig({
  plugins: [preact()],
  base: "./",
  build: {
    outDir: "../wwwroot",
    emptyOutDir: true,
    sourcemap: false
  }
});
