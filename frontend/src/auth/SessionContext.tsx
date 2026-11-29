import { createContext, useContext, type ReactNode } from 'react';

export type Session = { authenticated: boolean; email: string | null; roles: string[] };
const SessionContext = createContext<{ session: Session; signOut: () => void } | null>(null);

export function SessionProvider({ value, children }: { value: { session: Session; signOut: () => void }; children: ReactNode }) {
  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}

export function useSession() {
  return useContext(SessionContext) ?? {
    session: { authenticated: false, email: null, roles: [] },
    signOut: () => {},
  };
}
