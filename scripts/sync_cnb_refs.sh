#!/usr/bin/env bash
# Run in the full GitHub Actions checkout. Never force an existing branch or tag.
set -euo pipefail
: "${CNB_REPO:?}" "${RELEASE_TAG:?}" "${RELEASE_COMMIT:?}"
[[ "$CNB_REPO" =~ ^[[:alnum:]_-][[:alnum:]_.-]*(/[[:alnum:]_-][[:alnum:]_.-]*)+$ ]]
[[ "$RELEASE_TAG" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]]
tag="refs/tags/$RELEASE_TAG"
[[ "$(git rev-parse --verify "$tag^{commit}")" == "$RELEASE_COMMIT" ]]
url="https://cnb.cool/$CNB_REPO.git"
export GIT_TERMINAL_PROMPT=0

# Only the Git subprocess sees the optional repository secret. No credentials
# are placed in the remote URL, the credential store or the checkout.
git_cnb() {
  git -c credential.helper= -c http.followRedirects=false \
    -c 'credential.helper=!f() { if [ "$1" = get ] && [ -n "$CNB_TOKEN" ]; then printf "username=cnb\npassword=%s\n" "$CNB_TOKEN"; fi; }; f' "$@"
}

refs=$(git_cnb ls-remote "$url" refs/heads/main "$tag")
remote_tag=$(awk -v tag="$tag" '$2 == tag { print $1 }' <<< "$refs")
remote_main=$(awk '$2 == "refs/heads/main" { print $1 }' <<< "$refs")
if [[ -n "$remote_tag" && "$remote_tag" != "$(git rev-parse "$tag")" ]]; then
  echo "::error::CNB already has a different $RELEASE_TAG. No refs changed."
  exit 1
fi

if [[ -z "${CNB_TOKEN:-}" ]]; then
  if [[ -z "$remote_tag" ]]; then
    echo "::error::GitHub release is public. Push the same tag to CNB: git push cnb $tag"
    exit 1
  fi
  echo "Matching tag present. CNB publishes with its temporary build token."
  exit 0
fi

specs=()
if [[ -z "$remote_main" ]] || { [[ "$remote_main" != "$RELEASE_COMMIT" ]] && git merge-base --is-ancestor "$remote_main" "$RELEASE_COMMIT"; }; then
  specs+=("$RELEASE_COMMIT:refs/heads/main")
elif ! git merge-base --is-ancestor "$RELEASE_COMMIT" "$remote_main"; then
  echo "::error::CNB main and the release commit have diverged. No refs changed."
  exit 1
fi
if [[ -z "$remote_tag" ]]; then
  specs+=("$tag:$tag")
fi
if (( ${#specs[@]} )); then
  git_cnb push --porcelain "$url" "${specs[@]}"
fi
