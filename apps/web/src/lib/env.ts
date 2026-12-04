/**
 * Dev tooling (design kit, sample page, dev identity switcher) ships in `vite dev` and in images built with
 * VITE_DEV_ROUTES=true (local Compose and CI). Release images leave it off. The API ignores identity headers
 * unless it runs with Epms:DevAuth in Development, so the switcher grants nothing by itself.
 */
export const devTools = import.meta.env.DEV || import.meta.env.VITE_DEV_ROUTES === 'true';
