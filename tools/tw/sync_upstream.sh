#!/usr/bin/env bash
# 把原版 poe2pricer 的新版本合併進來（只從上游讀取，絕不推送）。
#   tools/tw/sync_upstream.sh [--check] [標籤]     標籤省略時為最新的正式版
# 結果（最後一行與結束碼）：up-to-date 0、new 0（--check）、merged 0、conflicts 2。
# 合併在新分支 upstream/<標籤> 進行，不動目前分支；有衝突時還原並列出檔案，由人（或 AI）處理。
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
UPSTREAM=https://github.com/saxe78/poe2pricer.git
check=; [ "${1:-}" = --check ] && { check=1; shift; }
git remote get-url upstream > /dev/null 2>&1 || git remote add upstream "$UPSTREAM"
git remote set-url --push upstream no-push-to-upstream
# 上游標籤放在自己的名稱空間，不與本專案的版本標籤混在一起。
git fetch --quiet --no-tags upstream '+refs/tags/v*:refs/upstream-tags/v*'
tag=${1:-$(git for-each-ref --format='%(refname:lstrip=2)' refs/upstream-tags | grep -E '^v[0-9]+\.[0-9]+\.[0-9]+$' | sort -V | tail -1)}
ref=refs/upstream-tags/$tag
if git merge-base --is-ancestor "$ref^{commit}" HEAD; then echo "目前已包含上游 $tag"; echo up-to-date; exit 0; fi
echo "上游新版本：$tag"
git log --oneline "HEAD..$ref" | sed 's/^/  /' | head -50
git diff --stat "HEAD...$ref" | tail -40
[ -n "$check" ] && { echo new; exit 0; }
[ -z "$(git status --porcelain --untracked-files=no)" ] || { echo '工作目錄有未提交的修改'; exit 1; }
# .gitattributes 標示 merge=ours 的檔案（說明、發佈流程）保留本專案的內容。
git config merge.ours.driver true
git switch --quiet -c "upstream/$tag"
if ! git merge --no-ff --no-edit -m "合併上游 poe2pricer $tag" "$ref^{commit}"; then
  echo '有衝突的檔案：'; git diff --name-only --diff-filter=U | sed 's/^/  /'
  git merge --abort; git switch --quiet -; git branch --quiet -D "upstream/$tag"
  echo conflicts; exit 2
fi
echo merged
