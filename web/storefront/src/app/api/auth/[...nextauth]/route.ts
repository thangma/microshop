import { handlers } from "@/lib/auth";

/** The two Auth.js endpoints: the authorization response lands here, and `/session` is its echo. */
export const { GET, POST } = handlers;
