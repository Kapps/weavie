import { defineConfig } from "@playwright/test";

export default defineConfig({
  timeout: 180_000,
  workers: 1,
  globalSetup: "../harness/temp-root.ts",
});
