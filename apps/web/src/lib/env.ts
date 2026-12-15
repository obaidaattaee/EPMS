/**
 * Dev tooling (design kit, sample page, dev identity switcher) only when VITE_DEV_ROUTES=true: the E2E stack in CI, or a
 * developer who sets EPMS_DEV_TOOLS=true. Off by default everywhere else, the Vite dev server included, so the app always
 * starts at the real sign-in. The API ignores identity headers unless it runs with Epms:DevAuth in Development, so the
 * switcher grants nothing by itself.
 */
export const devTools = import.meta.env.VITE_DEV_ROUTES === 'true';
