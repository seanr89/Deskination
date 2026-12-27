import React, {
  createContext,
  useContext,
  useState,
  useEffect,
  useCallback,
  useRef,
} from 'react';
import type { User as FirebaseUser, IdTokenResult } from 'firebase/auth';
import {
  hasFirebaseConfig,
  setRuntimeFirebaseConfig,
  removeRuntimeFirebaseConfig,
} from '../config/firebase';
import {
  signInWithEmail,
  signUpWithEmail,
  signOutFirebaseUser,
  sendPasswordReset as sendPasswordResetService,
  updateCurrentUserPassword,
  getCurrentIdToken,
  subscribeToAuthChanges,
  mapFirebaseUserToWorkspaceUser,
  mapFirebaseAuthError,
} from '../services/authService';
import {
  useWorkspaceDataContext,
  useWorkspaceActions,
} from './DeskBookingContext';
import { fetchCurrentUser } from '../services/apiClient';
import type {
  AuthContextValue,
  AuthErrorDetails,
  FirebaseClientConfig,
  SignInCredentials,
  SignUpCredentials,
  UserProfileMetadata,
} from '../types/auth';
import type { User as WorkspaceUser, UserDirectoryItem } from '../types/deskBooking';

const AuthContext = createContext<AuthContextValue | undefined>(undefined);

function isSameWorkspaceProfile(a: WorkspaceUser, b: WorkspaceUser): boolean {
  return (
    a.id === b.id &&
    a.email.trim().toLowerCase() === b.email.trim().toLowerCase() &&
    a.name === b.name &&
    a.department === b.department &&
    a.jobTitle === b.jobTitle &&
    a.avatarColor === b.avatarColor &&
    a.role === b.role
  );
}

export const AuthProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const { users, currentUser } = useWorkspaceDataContext();
  const { upsertUser } = useWorkspaceActions();
  const usersRef = useRef<UserDirectoryItem[]>(users);
  usersRef.current = users;
  const syncSeqRef = useRef<number>(0);

  const [isFirebaseConfigured, setIsFirebaseConfigured] = useState<boolean>(() =>
    hasFirebaseConfig()
  );
  const [firebaseUser, setFirebaseUser] = useState<FirebaseUser | null>(null);
  const [tokenResult, setTokenResult] = useState<IdTokenResult | null>(null);
  const [idToken, setIdToken] = useState<string | null>(null);
  const [isLoading, setIsLoading] = useState<boolean>(() => hasFirebaseConfig());
  const [error, setError] = useState<AuthErrorDetails | null>(null);
  const [configVersion, setConfigVersion] = useState(0);

  const syncWorkspaceProfile = useCallback(
    async (
      fbUser: FirebaseUser,
      tokenRes: IdTokenResult | null,
      overrideMeta?: UserProfileMetadata
    ): Promise<WorkspaceUser> => {
      const seq = ++syncSeqRef.current;
      const normalizedEmail = (fbUser.email || '').trim().toLowerCase();
      const existingMatch = usersRef.current.find(
        u => Boolean(u.email) && u.email!.trim().toLowerCase() === normalizedEmail
      );

      let remoteMe: WorkspaceUser | null = null;
      if (!existingMatch && !overrideMeta) {
        try {
          remoteMe = await fetchCurrentUser();
        } catch {
          // Offline or brand-new user; fall back to Firebase profile mapping
          remoteMe = null;
        }
      }

      const candidateUsers = remoteMe
        ? [...usersRef.current, remoteMe]
        : usersRef.current;
      const mapped = mapFirebaseUserToWorkspaceUser(
        fbUser,
        candidateUsers,
        tokenRes,
        overrideMeta
      );

      if (seq === syncSeqRef.current) {
        if (remoteMe && isSameWorkspaceProfile(mapped, remoteMe)) {
          upsertUser(remoteMe, { skipPersist: true });
        } else {
          upsertUser(mapped);
        }
      }

      return mapped;
    },
    [upsertUser]
  );

  // Subscribe to Firebase Auth state changes when Firebase is configured
  useEffect(() => {
    const configured = hasFirebaseConfig();
    setIsFirebaseConfigured(configured);

    if (!configured) {
      setFirebaseUser(null);
      setTokenResult(null);
      setIdToken(null);
      setIsLoading(false);
      return;
    }

    setIsLoading(true);
    const unsubscribe = subscribeToAuthChanges((fbUser, tokenRes) => {
      setFirebaseUser(fbUser);
      setTokenResult(tokenRes);
      setIdToken(tokenRes?.token || null);

      if (fbUser) {
        void syncWorkspaceProfile(fbUser, tokenRes);
      } else {
        syncSeqRef.current += 1;
      }

      setIsLoading(false);
    });

    return () => {
      unsubscribe();
    };
  }, [configVersion, syncWorkspaceProfile]);

  const signIn = useCallback(
    async (credentials: SignInCredentials): Promise<WorkspaceUser> => {
      setError(null);
      try {
        const { firebaseUser: fbUser, tokenResult: tokenRes } =
          await signInWithEmail(credentials);
        setFirebaseUser(fbUser);
        setTokenResult(tokenRes);
        setIdToken(tokenRes.token);
        return await syncWorkspaceProfile(fbUser, tokenRes);
      } catch (err) {
        const mappedError = (err as AuthErrorDetails)?.code
          ? (err as AuthErrorDetails)
          : mapFirebaseAuthError(err);
        setError(mappedError);
        throw mappedError;
      }
    },
    [syncWorkspaceProfile]
  );

  const signUp = useCallback(
    async (credentials: SignUpCredentials): Promise<WorkspaceUser> => {
      setError(null);
      try {
        const {
          firebaseUser: fbUser,
          tokenResult: tokenRes,
          metadata,
        } = await signUpWithEmail(credentials);
        setFirebaseUser(fbUser);
        setTokenResult(tokenRes);
        setIdToken(tokenRes.token);
        return await syncWorkspaceProfile(fbUser, tokenRes, metadata);
      } catch (err) {
        const mappedError = (err as AuthErrorDetails)?.code
          ? (err as AuthErrorDetails)
          : mapFirebaseAuthError(err);
        setError(mappedError);
        throw mappedError;
      }
    },
    [syncWorkspaceProfile]
  );

  const signOut = useCallback(async (): Promise<void> => {
    setError(null);
    syncSeqRef.current += 1;
    if (isFirebaseConfigured) {
      await signOutFirebaseUser();
    }
    setFirebaseUser(null);
    setTokenResult(null);
    setIdToken(null);
  }, [isFirebaseConfigured]);

  const sendPasswordReset = useCallback(async (email: string): Promise<void> => {
    setError(null);
    try {
      await sendPasswordResetService(email);
    } catch (err) {
      const mappedError = (err as AuthErrorDetails)?.code
        ? (err as AuthErrorDetails)
        : mapFirebaseAuthError(err);
      setError(mappedError);
      throw mappedError;
    }
  }, []);

  const updatePassword = useCallback(
    async (currentPassword: string, newPassword: string): Promise<void> => {
      setError(null);
      try {
        await updateCurrentUserPassword(currentPassword, newPassword);
      } catch (err) {
        const mappedError = (err as AuthErrorDetails)?.code
          ? (err as AuthErrorDetails)
          : mapFirebaseAuthError(err);
        setError(mappedError);
        throw mappedError;
      }
    },
    []
  );

  const refreshIdToken = useCallback(async (forceRefresh = true): Promise<string | null> => {
    const token = await getCurrentIdToken(forceRefresh);
    setIdToken(token);
    return token;
  }, []);

  const saveRuntimeConfig = useCallback((config: FirebaseClientConfig): boolean => {
    setError(null);
    void setRuntimeFirebaseConfig(config).then(ok => {
      setIsFirebaseConfigured(ok);
      setConfigVersion(v => v + 1);
    });
    return true;
  }, []);

  const clearRuntimeConfig = useCallback(() => {
    setError(null);
    void removeRuntimeFirebaseConfig().then(() => {
      setIsFirebaseConfigured(hasFirebaseConfig());
      setConfigVersion(v => v + 1);
    });
  }, []);

  const clearError = useCallback(() => {
    setError(null);
  }, []);

  const isAuthenticated = Boolean(firebaseUser);
  const workspaceUser = isAuthenticated ? currentUser : null;

  return (
    <AuthContext.Provider
      value={{
        firebaseUser,
        workspaceUser,
        idToken,
        tokenResult,
        isLoading,
        isAuthenticated,
        isFirebaseConfigured,
        authMode: 'firebase',
        error,
        signIn,
        signUp,
        signOut,
        sendPasswordReset,
        updatePassword,
        refreshIdToken,
        saveRuntimeConfig,
        clearRuntimeConfig,
        clearError,
      }}
    >
      {children}
    </AuthContext.Provider>
  );
};

export const useAuthContext = (): AuthContextValue => {
  const context = useContext(AuthContext);
  if (!context) {
    throw new Error('useAuthContext must be used within an AuthProvider');
  }
  return context;
};
