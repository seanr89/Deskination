import React, { useCallback, useEffect, useId, useRef, useState } from 'react';
import { useWorkspaceDataContext } from '../context/DeskBookingContext';
import { useAuth } from '../hooks/useAuth';
import { User, Shield, LogOut, KeyRound, Users, Building2, ChevronDown, Check } from 'lucide-react';
import { hasAdminAccess, hasManagerAccess, isOwnerRole } from '../utils/roleUtils';

export type WorkspaceView = 'book' | 'dashboard' | 'team' | 'admin' | 'directory' | 'profile';

type ProfileMenuView = Extract<WorkspaceView, 'profile' | 'directory'>;

const PROFILE_MENU_ITEMS: ReadonlyArray<{
  view: ProfileMenuView;
  label: string;
}> = [
  { view: 'profile', label: 'Profile' },
  { view: 'directory', label: 'Office Directory' },
];

interface HeaderProps {
  currentView: WorkspaceView;
  onNavigate: (view: WorkspaceView) => void;
}

export const Header: React.FC<HeaderProps> = ({ currentView, onNavigate }) => {
  const { currentUser } = useWorkspaceDataContext();
  const { signOut } = useAuth();
  const canViewTeam = hasManagerAccess(currentUser.role);
  const canViewAdmin = hasAdminAccess(currentUser.role);

  const [isProfileMenuOpen, setIsProfileMenuOpen] = useState(false);
  const [focusedMenuIndex, setFocusedMenuIndex] = useState(0);
  const pendingFocusIndexRef = useRef<number | null>(null);
  const profileMenuContainerRef = useRef<HTMLDivElement | null>(null);
  const profileTriggerRef = useRef<HTMLButtonElement | null>(null);
  const menuItemRefs = useRef<Array<HTMLButtonElement | null>>([]);

  const baseId = useId();
  const profileTriggerId = `${baseId}-profile-trigger`;
  const profileMenuId = `${baseId}-profile-menu`;

  const displayName = currentUser.name || 'User';
  const userInitials = displayName
    .split(' ')
    .filter(Boolean)
    .map(n => n[0])
    .join('');
  const roleSubtitle = isOwnerRole(currentUser.role)
    ? 'Platform Owner'
    : currentUser.role === 'admin'
    ? 'Office Admin'
    : currentUser.role === 'manager'
    ? 'Team Manager'
    : currentUser.department;
  const isProfileSectionActive = currentView === 'profile' || currentView === 'directory';

  const closeProfileMenu = useCallback((restoreFocus = false) => {
    pendingFocusIndexRef.current = null;
    setIsProfileMenuOpen(false);
    if (restoreFocus) {
      profileTriggerRef.current?.focus();
    }
  }, []);

  const openProfileMenu = useCallback((focusIndex: number | null) => {
    pendingFocusIndexRef.current = focusIndex;
    if (focusIndex !== null) {
      setFocusedMenuIndex(focusIndex);
    }
    setIsProfileMenuOpen(true);
  }, []);

  const focusMenuItem = useCallback((index: number) => {
    const nextIndex =
      ((index % PROFILE_MENU_ITEMS.length) + PROFILE_MENU_ITEMS.length) %
      PROFILE_MENU_ITEMS.length;
    setFocusedMenuIndex(nextIndex);
    menuItemRefs.current[nextIndex]?.focus();
  }, []);

  const handleNavigate = useCallback(
    (view: WorkspaceView) => {
      closeProfileMenu(false);
      onNavigate(view);
    },
    [closeProfileMenu, onNavigate]
  );

  useEffect(() => {
    if (isProfileMenuOpen && pendingFocusIndexRef.current !== null) {
      const targetIndex = pendingFocusIndexRef.current;
      pendingFocusIndexRef.current = null;
      menuItemRefs.current[targetIndex]?.focus();
    }
  }, [isProfileMenuOpen]);

  useEffect(() => {
    if (!isProfileMenuOpen || typeof document === 'undefined') {
      return;
    }

    const handlePointerDown = (event: PointerEvent) => {
      const target = event.target as Node | null;
      if (
        profileMenuContainerRef.current &&
        target &&
        !profileMenuContainerRef.current.contains(target)
      ) {
        closeProfileMenu(false);
      }
    };

    const handleFocusIn = (event: FocusEvent) => {
      const target = event.target as Node | null;
      if (
        profileMenuContainerRef.current &&
        target &&
        !profileMenuContainerRef.current.contains(target)
      ) {
        closeProfileMenu(false);
      }
    };

    const handleDocumentKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault();
        const activeElement = document.activeElement;
        const wasInside = Boolean(
          profileMenuContainerRef.current &&
            activeElement &&
            profileMenuContainerRef.current.contains(activeElement)
        );
        closeProfileMenu(wasInside);
      }
    };

    document.addEventListener('pointerdown', handlePointerDown);
    document.addEventListener('focusin', handleFocusIn);
    document.addEventListener('keydown', handleDocumentKeyDown);

    return () => {
      document.removeEventListener('pointerdown', handlePointerDown);
      document.removeEventListener('focusin', handleFocusIn);
      document.removeEventListener('keydown', handleDocumentKeyDown);
    };
  }, [isProfileMenuOpen, closeProfileMenu]);

  const handleProfileTriggerClick = (event: React.MouseEvent<HTMLButtonElement>) => {
    if (isProfileMenuOpen) {
      closeProfileMenu(false);
    } else {
      openProfileMenu(event.detail === 0 ? 0 : null);
    }
  };

  const handleProfileTriggerKeyDown = (event: React.KeyboardEvent<HTMLButtonElement>) => {
    if (event.key === 'ArrowDown') {
      event.preventDefault();
      if (isProfileMenuOpen) {
        focusMenuItem(0);
      } else {
        openProfileMenu(0);
      }
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      const lastIndex = PROFILE_MENU_ITEMS.length - 1;
      if (isProfileMenuOpen) {
        focusMenuItem(lastIndex);
      } else {
        openProfileMenu(lastIndex);
      }
    } else if (event.key === 'Escape' && isProfileMenuOpen) {
      event.preventDefault();
      event.stopPropagation();
      closeProfileMenu(true);
    }
  };

  const handleProfileMenuKeyDown = (event: React.KeyboardEvent<HTMLDivElement>) => {
    if (event.key === 'ArrowDown') {
      event.preventDefault();
      focusMenuItem(focusedMenuIndex + 1);
    } else if (event.key === 'ArrowUp') {
      event.preventDefault();
      focusMenuItem(focusedMenuIndex - 1);
    } else if (event.key === 'Home') {
      event.preventDefault();
      focusMenuItem(0);
    } else if (event.key === 'End') {
      event.preventDefault();
      focusMenuItem(PROFILE_MENU_ITEMS.length - 1);
    } else if (event.key === 'Escape') {
      event.preventDefault();
      event.stopPropagation();
      closeProfileMenu(true);
    } else if (event.key === 'Tab') {
      profileTriggerRef.current?.focus();
      closeProfileMenu(false);
    }
  };

  const handleSelectProfileMenuView = (
    view: ProfileMenuView,
    event: React.MouseEvent<HTMLButtonElement>
  ) => {
    onNavigate(view);
    closeProfileMenu(event.detail === 0);
  };

  return (
    <header className="sticky top-0 z-40 bg-white border-b border-slate-200">
      <div className="max-w-7xl mx-auto px-4 sm:px-6 lg:px-8">
        <div className="flex items-center justify-between gap-8 h-16">
          
          {/* Zone 1: Single text element Brand Zone */}
          <div className="flex items-center gap-3 shrink-0">
            <button
              type="button"
              onClick={() => handleNavigate('book')}
              className="flex items-center gap-2 text-left group rounded-lg focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-indigo-600"
            >
              <div className="w-8 h-8 rounded-lg bg-slate-900 text-white flex items-center justify-center font-bold text-sm">
                DN
              </div>
              <span className="text-lg font-bold tracking-tight text-slate-900 whitespace-nowrap">
                Deskination
              </span>
            </button>
          </div>

          {/* Zone 2: Clean single-line navigation links */}
          <nav aria-label="Primary" className="hidden md:flex items-center gap-1 text-sm font-medium">
            <button
              type="button"
              onClick={() => handleNavigate('book')}
              aria-current={currentView === 'book' ? 'page' : undefined}
              className={`px-3 py-2 rounded-md transition-colors whitespace-nowrap focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-indigo-600 ${
                currentView === 'book'
                  ? 'text-slate-900 bg-slate-100 font-semibold'
                  : 'text-slate-600 hover:text-slate-900 hover:bg-slate-50'
              }`}
            >
              Book a Desk
            </button>
            <button
              type="button"
              onClick={() => handleNavigate('dashboard')}
              aria-current={currentView === 'dashboard' ? 'page' : undefined}
              className={`px-3 py-2 rounded-md transition-colors whitespace-nowrap focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-indigo-600 ${
                currentView === 'dashboard'
                  ? 'text-slate-900 bg-slate-100 font-semibold'
                  : 'text-slate-600 hover:text-slate-900 hover:bg-slate-50'
              }`}
            >
              My Dashboard
            </button>
            {canViewTeam && (
              <button
                type="button"
                onClick={() => handleNavigate('team')}
                aria-current={currentView === 'team' ? 'page' : undefined}
                className={`px-3 py-2 rounded-md transition-colors whitespace-nowrap flex items-center gap-1.5 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-indigo-600 ${
                  currentView === 'team'
                    ? 'text-teal-900 bg-teal-50 font-semibold'
                    : 'text-slate-600 hover:text-teal-900 hover:bg-teal-50/50'
                }`}
              >
                <Users className="w-3.5 h-3.5 text-teal-600" aria-hidden="true" />
                My Team
              </button>
            )}
            {canViewAdmin && (
              <button
                type="button"
                onClick={() => handleNavigate('admin')}
                aria-current={currentView === 'admin' ? 'page' : undefined}
                className={`px-3 py-2 rounded-md transition-colors whitespace-nowrap flex items-center gap-1.5 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-indigo-600 ${
                  currentView === 'admin'
                    ? 'text-indigo-900 bg-indigo-50 font-semibold'
                    : 'text-slate-600 hover:text-indigo-900 hover:bg-indigo-50/50'
                }`}
              >
                <Shield className="w-3.5 h-3.5 text-indigo-600" aria-hidden="true" />
                Office Management
              </button>
            )}
          </nav>

          {/* Zone 3: Auth indicator, nested Profile menu & Sign Out */}
          <div className="flex items-center gap-2.5 shrink-0">
            <span
              role="img"
              aria-label="Authenticated via Firebase Auth"
              className="hidden sm:inline-flex items-center justify-center p-1.5 rounded-full border bg-emerald-50 text-emerald-800 border-emerald-200"
              title="Authenticated via Firebase Auth"
            >
              <KeyRound className="w-3.5 h-3.5" aria-hidden="true" />
            </span>

            <div ref={profileMenuContainerRef} className="relative">
              <button
                ref={profileTriggerRef}
                id={profileTriggerId}
                type="button"
                onClick={handleProfileTriggerClick}
                onKeyDown={handleProfileTriggerKeyDown}
                aria-haspopup="menu"
                aria-expanded={isProfileMenuOpen}
                aria-controls={profileMenuId}
                aria-label={`${displayName}, profile and directory`}
                data-active={isProfileSectionActive ? 'true' : undefined}
                className={`flex items-center gap-2.5 py-1.5 px-3 rounded-lg border transition-colors text-left focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-indigo-600 ${
                  isProfileSectionActive
                    ? 'border-indigo-600 bg-indigo-50/70 ring-1 ring-indigo-600'
                    : isProfileMenuOpen
                    ? 'border-slate-300 bg-slate-100'
                    : 'border-slate-200 bg-slate-50/50 hover:border-slate-300 hover:bg-slate-100/70'
                }`}
              >
                <div className={`w-7 h-7 rounded-full ${currentUser.avatarColor} text-white flex items-center justify-center text-xs font-semibold shrink-0`}>
                  {userInitials}
                </div>
                <div className="hidden lg:block">
                  <div className="text-xs font-semibold text-slate-900 leading-tight">
                    {currentUser.name}
                  </div>
                  <div className="text-[11px] text-slate-500 leading-tight">
                    {roleSubtitle}
                  </div>
                </div>
                <ChevronDown
                  className={`w-3.5 h-3.5 text-slate-500 shrink-0 transition-transform motion-reduce:transition-none ${
                    isProfileMenuOpen ? 'rotate-180' : ''
                  }`}
                  aria-hidden="true"
                />
              </button>

              {isProfileMenuOpen && (
                <div
                  id={profileMenuId}
                  role="menu"
                  aria-labelledby={profileTriggerId}
                  onKeyDown={handleProfileMenuKeyDown}
                  className="absolute end-0 top-full mt-2 w-60 max-w-[calc(100dvw-2rem)] rounded-xl border border-slate-200 bg-white py-1.5 shadow-lg shadow-slate-900/10 z-50"
                >
                  <div className="px-3.5 py-2 border-b border-slate-100">
                    <div className="text-xs font-semibold text-slate-900 leading-tight truncate">
                      {currentUser.name}
                    </div>
                    <div className="text-[11px] text-slate-500 leading-tight truncate">
                      {roleSubtitle}
                    </div>
                  </div>
                  {PROFILE_MENU_ITEMS.map((item, index) => {
                    const isActive = currentView === item.view;
                    const Icon = item.view === 'profile' ? User : Building2;
                    return (
                      <button
                        key={item.view}
                        ref={el => {
                          menuItemRefs.current[index] = el;
                        }}
                        type="button"
                        role="menuitem"
                        tabIndex={focusedMenuIndex === index ? 0 : -1}
                        aria-current={isActive ? 'page' : undefined}
                        onClick={event => handleSelectProfileMenuView(item.view, event)}
                        onMouseEnter={() => setFocusedMenuIndex(index)}
                        className={`w-full min-h-10 px-3.5 py-2 flex items-center gap-2.5 text-sm transition-colors focus-visible:outline-2 focus-visible:outline-offset-[-2px] focus-visible:outline-indigo-600 ${
                          isActive
                            ? 'bg-indigo-50 text-indigo-900 font-semibold'
                            : 'text-slate-700 hover:bg-slate-50 hover:text-slate-900'
                        }`}
                      >
                        <Icon className="w-4 h-4 shrink-0" aria-hidden="true" />
                        <span className="flex-1 text-left">{item.label}</span>
                        {isActive && (
                          <Check className="w-3.5 h-3.5 text-indigo-600 shrink-0" aria-hidden="true" />
                        )}
                      </button>
                    );
                  })}
                </div>
              )}
            </div>

            <button
              type="button"
              onClick={() => void signOut()}
              className="p-2 rounded-lg border border-slate-200 text-slate-600 hover:text-rose-700 hover:border-rose-200 hover:bg-rose-50 transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-indigo-600"
              title="Sign Out"
              aria-label="Sign Out"
            >
              <LogOut className="w-4 h-4" />
            </button>
          </div>

        </div>

        {/* Mobile Sub-Navigation Bar */}
        <div className="flex md:hidden border-t border-slate-200 py-2 gap-2 overflow-x-auto text-xs">
          <button
            type="button"
            onClick={() => handleNavigate('book')}
            aria-current={currentView === 'book' ? 'page' : undefined}
            className={`px-3 py-1.5 rounded-md whitespace-nowrap font-medium ${
              currentView === 'book' ? 'bg-slate-900 text-white' : 'text-slate-600 bg-slate-100'
            }`}
          >
            Book a Desk
          </button>
          <button
            type="button"
            onClick={() => handleNavigate('dashboard')}
            aria-current={currentView === 'dashboard' ? 'page' : undefined}
            className={`px-3 py-1.5 rounded-md whitespace-nowrap font-medium ${
              currentView === 'dashboard' ? 'bg-slate-900 text-white' : 'text-slate-600 bg-slate-100'
            }`}
          >
            My Dashboard
          </button>
          {canViewTeam && (
            <button
              type="button"
              onClick={() => handleNavigate('team')}
              aria-current={currentView === 'team' ? 'page' : undefined}
              className={`px-3 py-1.5 rounded-md whitespace-nowrap font-medium flex items-center gap-1 ${
                currentView === 'team' ? 'bg-teal-700 text-white' : 'text-teal-700 bg-teal-50'
              }`}
            >
              <Users className="w-3 h-3" aria-hidden="true" />
              My Team
            </button>
          )}
          {canViewAdmin && (
            <button
              type="button"
              onClick={() => handleNavigate('admin')}
              aria-current={currentView === 'admin' ? 'page' : undefined}
              className={`px-3 py-1.5 rounded-md whitespace-nowrap font-medium flex items-center gap-1 ${
                currentView === 'admin' ? 'bg-indigo-700 text-white' : 'text-indigo-700 bg-indigo-50'
              }`}
            >
              <Shield className="w-3 h-3" aria-hidden="true" />
              Office Admin
            </button>
          )}
          <button
            type="button"
            onClick={() => handleNavigate('profile')}
            aria-current={currentView === 'profile' ? 'page' : undefined}
            className={`px-3 py-1.5 rounded-md whitespace-nowrap font-medium flex items-center gap-1 ${
              currentView === 'profile' ? 'bg-slate-900 text-white' : 'text-slate-600 bg-slate-100'
            }`}
          >
            <User className="w-3 h-3" aria-hidden="true" />
            Profile
          </button>
        </div>

      </div>
    </header>
  );
};
