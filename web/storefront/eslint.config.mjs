import { dirname } from "node:path";
import { fileURLToPath } from "node:url";
import { FlatCompat } from "@eslint/eslintrc";

/**
 * Next's rules (`next/core-web-vitals` plus the TypeScript set) are still shipped as an eslintrc
 * config, so the flat configuration wraps them through `FlatCompat` - the shape Next 15 documents for
 * ESLint 9. `npm run lint` runs `eslint .` over the same rules the build checks.
 */
const compat = new FlatCompat({ baseDirectory: dirname(fileURLToPath(import.meta.url)) });

const config = [
  ...compat.extends("next/core-web-vitals", "next/typescript"),
  {
    ignores: [".next/**", "node_modules/**", "next-env.d.ts"],
  },
];

export default config;
