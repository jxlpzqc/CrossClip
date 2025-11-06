#!/usr/bin/env bash
set -euo pipefail

# 配置 Windows 端地址与端口
WIN_HOST="${WIN_HOST:-127.0.0.1}"
WIN_PORT="${WIN_PORT:-18573}"
BASE_URL="http://${WIN_HOST}:${WIN_PORT}"

usage() {
  echo "Usage: $0 {copy|c|paste|p}"
  echo "  copy(c): 从 Windows 复制到 Linux 剪贴板"
  echo "  paste(p): 从 Linux 粘贴到 Windows 剪贴板"
}

# 读取两行响应：第一行type，第二行base64
do_copy() {
  tmp="$(mktemp)"
  trap 'rm -f "$tmp"' EXIT
  # 保存原样（不进行自动换行转换）
  curl -fsS "${BASE_URL}/copy" -o "$tmp" || {
    echo "Failed to fetch from Windows" >&2
    exit 1
  }

  # 拆出第一行和第二行
  type="$(head -n1 "$tmp" | tr -d '\r' | tr 'A-Z' 'a-z')"
  # 使用 tail -n +2 获取第二行及之后合并（容错）
  base64data="$(tail -n +2 "$tmp" | tr -d '\r')"

  if [ -z "$type" ] || [ -z "$base64data" ]; then
    echo "Empty clipboard or invalid response" >&2
    exit 2
  fi

  if [ "$type" = "string" ] || [ "$type" = "text" ]; then
    # Base64 -> UTF-8 文本
    printf "%s" "$base64data" | base64 -d | xclip -selection clipboard -in
    echo "Copied text from Windows to Linux clipboard."
  elif [ "$type" = "image" ] || [ "$type" = "png" ]; then
    imgfile="$(mktemp --suffix=.png)"
    trap 'rm -f "$tmp" "$imgfile"' EXIT
    printf "%s" "$base64data" | base64 -d > "$imgfile"
    # xclip 处理图片（image/png 目标）
    xclip -selection clipboard -t image/png -i "$imgfile"
    echo "Copied image from Windows to Linux clipboard."
  else
    echo "Unknown type: $type" >&2
    exit 3
  fi
}

# 从 Linux 剪贴板读取，优先图片，再文本
do_paste() {
  # 尝试图片
  if xclip -selection clipboard -t TARGETS -o 2>/dev/null | grep -qiE 'image/png|image/jpeg|image/bmp'; then
    # 直接请求 image/png，如果不可用再尝试 jpeg 转换（多数桌面能导出 png）
    if xclip -selection clipboard -t image/png -o > /dev/null 2>&1; then
      data_b64="$(xclip -selection clipboard -t image/png -o | base64 -w0)"
      type="image"
    else
      # 退化：导出为 image/bmp 再转为 png 可能需要转换工具，这里直接尝试 jpeg
      if xclip -selection clipboard -t image/jpeg -o > /dev/null 2>&1; then
        data_b64="$(xclip -selection clipboard -t image/jpeg -o | base64 -w0)"
        # Windows 端能读取 JPEG 并以 Image.FromStream 载入，再写入剪贴板
        type="image"
      else
        echo "Image detected but cannot extract as PNG/JPEG." >&2
        exit 4
      fi
    fi
  else
    # 读取文本（UTF-8）
    if xclip -selection clipboard -o > /dev/null 2>&1; then
      data_b64="$(xclip -selection clipboard -o | base64 -w0)"
      type="string"
    else
      echo "No clipboard content on Linux." >&2
      exit 5
    fi
  fi

  payload="${type}
${data_b64}"

  # 发送到 Windows
  curl -fsS -X POST --data-binary "$payload" "${BASE_URL}/paste" >/dev/null
  echo "Pasted ${type} from Linux to Windows clipboard."
}

case "${1:-}" in
  copy)
  c)
    do_copy ;;
  paste)
  p)
    do_paste ;;
  *) usage; exit 1 ;;
esac