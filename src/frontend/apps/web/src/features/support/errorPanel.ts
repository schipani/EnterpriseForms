/**
 * Second public entrypoint of the `support` feature (Phase C15): the shared failure presentation alone, for the app shell (which installs
 * the ErrorPanel interceptor) and for the small shell-mounted record challenge components, so neither loads the lazily routed support
 * pages. Everything else imports `ErrorPanel` from `index.ts`.
 */
export { ErrorPanel, ErrorPanelInterceptorContext, type ErrorPanelInterceptor } from "./components/ErrorPanel";
