#!/usr/bin/env bash
set -euo pipefail

# =============================================================================
# sync-ui-deploy-config.sh
# =============================================================================
# Creates or updates GitHub Actions Secrets & Variables required by
# .github/workflows/deploy-desk-ui.yml from a local env file (default:
# src/clients/desk-ui/.env.production.local).
#
# Compatible with macOS bash 3.2+ and Linux bash 4+.
# Requires GitHub CLI (`gh`) authenticated with repo admin access.
# =============================================================================

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
TEMPLATE_FILE="${SCRIPT_DIR}/ui-deploy.env.example"
ENV_FILE="${REPO_ROOT}/src/clients/desk-ui/.env.production.local"

MODE="sync"
DRY_RUN="false"
FORCE="false"
ALLOW_PLACEHOLDERS="false"
TRIGGER_DEPLOY="false"
SKIP_SWA_TOKEN="false"
GH_REPO=""
GH_ENV=""

usage() {
  cat <<EOF
Usage: $(basename "$0") [OPTIONS]

Create or update GitHub Actions Secrets and Variables for Deskination UI
(.github/workflows/deploy-desk-ui.yml) from a local env file.

Options:
  --init                   Create ${ENV_FILE#${REPO_ROOT}/} from placeholder template and exit
  --force                  Overwrite existing env file when used with --init
  --env-file <path>        Path to env file (default: src/clients/desk-ui/.env.production.local)
  --repo <owner/repo>      Target GitHub repository (defaults to current gh repo)
  --gh-env <name>          Target GitHub Actions Environment (e.g., production) instead of repo-level
  --skip-swa-token         Skip syncing AZURE_STATIC_WEB_APPS_API_TOKEN (e.g., if already configured)
  --allow-placeholders     Allow syncing REPLACE_ME_* placeholder values (not recommended for prod)
  --dry-run                Validate and print actions without modifying GitHub
  --trigger-deploy         Trigger deploy-desk-ui.yml via workflow_dispatch after syncing
  -h, --help               Show this help message

Examples:
  # 1. Generate a gitignored env file with placeholder records
  ./scripts/sync-ui-deploy-config.sh --init

  # 2. Edit src/clients/desk-ui/.env.production.local with your real values, then preview
  ./scripts/sync-ui-deploy-config.sh --dry-run

  # 3. Create/update GitHub Secrets & Variables and trigger a fresh UI deploy
  ./scripts/sync-ui-deploy-config.sh --trigger-deploy
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --init)
      MODE="init"
      shift
      ;;
    --force)
      FORCE="true"
      shift
      ;;
    --env-file)
      [[ $# -ge 2 ]] || { echo "Error: --env-file requires a path" >&2; exit 1; }
      ENV_FILE="$2"
      shift 2
      ;;
    --repo)
      [[ $# -ge 2 ]] || { echo "Error: --repo requires owner/repo" >&2; exit 1; }
      GH_REPO="$2"
      shift 2
      ;;
    --gh-env)
      [[ $# -ge 2 ]] || { echo "Error: --gh-env requires an environment name" >&2; exit 1; }
      GH_ENV="$2"
      shift 2
      ;;
    --skip-swa-token)
      SKIP_SWA_TOKEN="true"
      shift
      ;;
    --allow-placeholders)
      ALLOW_PLACEHOLDERS="true"
      shift
      ;;
    --dry-run)
      DRY_RUN="true"
      shift
      ;;
    --trigger-deploy)
      TRIGGER_DEPLOY="true"
      shift
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "Error: Unknown option '$1'" >&2
      echo "Run '$(basename "$0") --help' for usage." >&2
      exit 1
      ;;
  esac
done

# -----------------------------------------------------------------------------
# Mode: --init (generate local gitignored env file with placeholder records)
# -----------------------------------------------------------------------------
if [[ "${MODE}" == "init" ]]; then
  if [[ ! -f "${TEMPLATE_FILE}" ]]; then
    echo "Error: Template file not found at ${TEMPLATE_FILE}" >&2
    exit 1
  fi

  if [[ -f "${ENV_FILE}" && "${FORCE}" != "true" ]]; then
    echo "File already exists: ${ENV_FILE}"
    echo "Use --force to overwrite it, or edit it directly and re-run without --init."
    exit 0
  fi

  mkdir -p "$(dirname "${ENV_FILE}")"
  cp "${TEMPLATE_FILE}" "${ENV_FILE}"
  chmod 600 "${ENV_FILE}"
  echo "Created ${ENV_FILE} with placeholder records."
  echo ""
  echo "Next steps:"
  echo "  1. Fill in your real Firebase & Azure values in: ${ENV_FILE}"
  echo "  2. Preview changes: ./scripts/sync-ui-deploy-config.sh --dry-run"
  echo "  3. Apply to GitHub: ./scripts/sync-ui-deploy-config.sh --trigger-deploy"
  exit 0
fi

# -----------------------------------------------------------------------------
# Helpers for parsing KEY=VALUE from env file without executing shell code
# -----------------------------------------------------------------------------
trim() {
  local s="$1"
  s="${s#"${s%%[![:space:]]*}"}"
  s="${s%"${s##*[![:space:]]}"}"
  printf '%s' "$s"
}

strip_quotes() {
  local s="$1"
  if [[ ${#s} -ge 2 ]]; then
    if [[ "${s:0:1}" == '"' && "${s: -1}" == '"' ]]; then
      s="${s:1:${#s}-2}"
    elif [[ "${s:0:1}" == "'" && "${s: -1}" == "'" ]]; then
      s="${s:1:${#s}-2}"
    fi
  fi
  printf '%s' "$s"
}

get_env_value() {
  local target_key="$1"
  local value=""
  local line key raw_val

  while IFS= read -r line || [[ -n "${line}" ]]; do
    # Strip trailing CR for Windows CRLF files
    line="${line%$'\r'}"
    line="$(trim "${line}")"
    [[ -z "${line}" || "${line:0:1}" == "#" ]] && continue
    [[ "${line}" != *=* ]] && continue

    key="$(trim "${line%%=*}")"
    key="${key#export }"
    key="$(trim "${key}")"

    if [[ "${key}" == "${target_key}" ]]; then
      raw_val="$(trim "${line#*=}")"
      value="$(strip_quotes "${raw_val}")"
    fi
  done < "${ENV_FILE}"

  printf '%s' "${value}"
}

is_placeholder() {
  local val="$1"
  [[ "${val}" == *REPLACE_ME* ]]
}

# -----------------------------------------------------------------------------
# Preflight Checks
# -----------------------------------------------------------------------------
if [[ ! -f "${ENV_FILE}" ]]; then
  echo "Error: Env file not found: ${ENV_FILE}" >&2
  echo "Run './scripts/sync-ui-deploy-config.sh --init' to generate one with placeholder records." >&2
  exit 1
fi

if [[ "${DRY_RUN}" != "true" ]]; then
  if ! command -v gh >/dev/null 2>&1; then
    echo "Error: GitHub CLI ('gh') is not installed. Install it from https://cli.github.com/ or run with --dry-run." >&2
    exit 1
  fi
  if ! gh auth status >/dev/null 2>&1; then
    echo "Error: GitHub CLI is not authenticated. Run 'gh auth login' first." >&2
    exit 1
  fi
fi

# Required & optional keys matching .github/workflows/deploy-desk-ui.yml
REQUIRED_SECRETS=(
  "VITE_FIREBASE_API_KEY"
  "VITE_FIREBASE_AUTH_DOMAIN"
  "VITE_FIREBASE_PROJECT_ID"
  "VITE_FIREBASE_APP_ID"
)

if [[ "${SKIP_SWA_TOKEN}" != "true" ]]; then
  REQUIRED_SECRETS=("AZURE_STATIC_WEB_APPS_API_TOKEN" "${REQUIRED_SECRETS[@]}")
fi

OPTIONAL_SECRETS=(
  "VITE_FIREBASE_STORAGE_BUCKET"
  "VITE_FIREBASE_MESSAGING_SENDER_ID"
  "VITE_FIREBASE_MEASUREMENT_ID"
)

REQUIRED_VARS=(
  "VITE_API_BASE_URL"
)

# -----------------------------------------------------------------------------
# Validate values before touching GitHub
# -----------------------------------------------------------------------------
VALIDATION_ERRORS=0

check_required() {
  local key="$1"
  local val
  val="$(get_env_value "${key}")"
  if [[ -z "${val}" ]]; then
    echo "  [ERROR] ${key} is required but empty in ${ENV_FILE}" >&2
    VALIDATION_ERRORS=$((VALIDATION_ERRORS + 1))
  elif is_placeholder "${val}" && [[ "${ALLOW_PLACEHOLDERS}" != "true" ]]; then
    echo "  [ERROR] ${key} still contains a placeholder value (REPLACE_ME*). Update ${ENV_FILE} first." >&2
    VALIDATION_ERRORS=$((VALIDATION_ERRORS + 1))
  fi
}

echo "Validating configuration from: ${ENV_FILE}"

for key in "${REQUIRED_SECRETS[@]}"; do
  check_required "${key}"
done

for key in "${REQUIRED_VARS[@]}"; do
  check_required "${key}"
done

for key in "${OPTIONAL_SECRETS[@]}"; do
  val="$(get_env_value "${key}")"
  if [[ -n "${val}" ]] && is_placeholder "${val}" && [[ "${ALLOW_PLACEHOLDERS}" != "true" ]]; then
    echo "  [ERROR] ${key} contains a placeholder value (REPLACE_ME*). Replace it or leave it empty (\"\")." >&2
    VALIDATION_ERRORS=$((VALIDATION_ERRORS + 1))
  fi
done

API_URL_VAL="$(get_env_value "VITE_API_BASE_URL")"
if [[ "${API_URL_VAL}" == */ ]]; then
  echo "  [WARN]  VITE_API_BASE_URL ends with a trailing slash; stripping it automatically."
  API_URL_VAL="${API_URL_VAL%/}"
fi

if [[ "${VALIDATION_ERRORS}" -gt 0 ]]; then
  echo "" >&2
  echo "Aborted: ${VALIDATION_ERRORS} validation error(s) found." >&2
  echo "Tip: Pass --allow-placeholders only if you intentionally want to seed placeholder values in GitHub." >&2
  exit 1
fi

# -----------------------------------------------------------------------------
# Build shared gh CLI flags
# -----------------------------------------------------------------------------
GH_ARGS=()
if [[ -n "${GH_REPO}" ]]; then
  GH_ARGS+=(--repo "${GH_REPO}")
fi
if [[ -n "${GH_ENV}" ]]; then
  GH_ARGS+=(--env "${GH_ENV}")
fi

sync_secret() {
  local key="$1"
  local val="$2"

  if [[ "${DRY_RUN}" == "true" ]]; then
    echo "  [DRY-RUN] gh secret set ${key} ${GH_ARGS[*]:-}(value hidden, length=${#val})"
  else
    printf '%s' "${val}" | gh secret set "${key}" ${GH_ARGS[@]+"${GH_ARGS[@]}"}
    echo "  [OK]      Secret set/updated: ${key}"
  fi
}

sync_variable() {
  local key="$1"
  local val="$2"

  if [[ "${DRY_RUN}" == "true" ]]; then
    echo "  [DRY-RUN] gh variable set ${key} --body \"${val}\" ${GH_ARGS[*]:-}"
  else
    gh variable set "${key}" --body "${val}" ${GH_ARGS[@]+"${GH_ARGS[@]}"}
    echo "  [OK]      Variable set/updated: ${key}=${val}"
  fi
}

# -----------------------------------------------------------------------------
# Execute Sync (Create or Update — idempotent)
# -----------------------------------------------------------------------------
echo ""
if [[ "${DRY_RUN}" == "true" ]]; then
  echo "Dry-run mode enabled (no changes will be made to GitHub):"
else
  echo "Syncing GitHub Actions Secrets & Variables:"
fi

for key in "${REQUIRED_SECRETS[@]}"; do
  val="$(get_env_value "${key}")"
  sync_secret "${key}" "${val}"
done

for key in "${OPTIONAL_SECRETS[@]}"; do
  val="$(get_env_value "${key}")"
  if [[ -n "${val}" ]]; then
    sync_secret "${key}" "${val}"
  else
    echo "  [SKIP]    Optional secret empty: ${key}"
  fi
done

sync_variable "VITE_API_BASE_URL" "${API_URL_VAL}"

# -----------------------------------------------------------------------------
# Optional: Trigger Frontend Deploy workflow
# -----------------------------------------------------------------------------
if [[ "${TRIGGER_DEPLOY}" == "true" ]]; then
  echo ""
  WF_ARGS=()
  if [[ -n "${GH_REPO}" ]]; then
    WF_ARGS+=(--repo "${GH_REPO}")
  fi
  if [[ "${DRY_RUN}" == "true" ]]; then
    echo "  [DRY-RUN] gh workflow run deploy-desk-ui.yml ${WF_ARGS[*]:-}"
  else
    gh workflow run deploy-desk-ui.yml ${WF_ARGS[@]+"${WF_ARGS[@]}"}
    echo "  [OK]      Triggered workflow: deploy-desk-ui.yml"
  fi
fi

echo ""
echo "Done."
