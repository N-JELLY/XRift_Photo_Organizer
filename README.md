# XRift Photo Organizer

XRift で撮影した写真がダウンロードフォルダに保存された際に、正規表現で自動判定し、指定した保存先フォルダ内の年月ごとのサブフォルダ（既定: `yyyy-MM`）へ自動整理する Windows バックグラウンド常駐アプリです。

## 主な機能

- **バックグラウンド常駐（タスクトレイ）**
  - ウィンドウを閉じても通知領域（タスクトレイ）に常駐し、ダウンロードフォルダをリアルタイム監視します。
  - タスクトレイアイコンの色とドットで監視状態（監視中 / 一時停止 / エラー）が一目で分かります。
  - 多重起動を自動で防止し、既に常駐中に再起動すると既存ウィンドウを前面に表示します。
- **正規表現フィルタリング（複数パターン対応・カスタマイズ可能）**
  - 既定で以下の XRift 写真ファイル名に対応しています（`#` でコメント行を記述可能）。
    - 標準写真: `^xrift-photo-\d{4}-\d{2}-\d{2}T\d{2}-\d{2}-\d{2}-\d{3}Z(?: \(\d+\))?\.(?:png|jpe?g|webp)$`
    - TiltShift 写真: `^XRift_TiltShift_\d{8}_\d{6}_\d{3}(?: \(\d+\))?\.(?:png|jpe?g|webp)$`
  - `.crdownload` / `.part` / `.tmp` などのダウンロード中一時ファイルは自動で除外し、ブラウザのダウンロード完了・リネームおよびファイルロック解除を待ってから安全に移動します。
  - アプリ内の **「正規表現テスト」** タブで、実際のファイル名や監視フォルダのテストスキャン（移動なし）ができます。
- **年月フォルダ自動振り分け**
  - ファイル名に含まれる撮影日時を優先して年月フォルダを作成します（取得できない場合はファイル更新日時を使用）。
  - `xrift-photo-...Z.png` の UTC タイムスタンプを自動でローカル時刻（日本時間）に変換する設定を搭載（例: `2026-11-30T15-10-00-000Z` → `2026-12`）。
  - フォルダ形式は `yyyy-MM`（既定）、`yyyy\MM`、`yyyyMM`、`yyyy年MM月` など自由にカスタマイズ可能です。
- **安全なファイル操作**
  - 同名ファイルが存在する場合は既定で連番（`(1)`, `(2)`...）を付与して上書きを防止します（スキップ設定も可）。
  - 履歴一覧から **「開く」**（エクスプローラーでファイルを選択表示）および **「元に戻す」**（移動をアンドゥ）が可能です。
  - **「ダウンロードフォルダを今すぐ整理」** および **「保存先の未整理ファイルも年月整理」** 機能を搭載（移動前にプレビュー確認画面を表示）。
- **Windows 自動起動対応**
  - 設定画面またはトレイメニューから「Windows 起動時に自動起動」をワンクリックで切り替えられます（`--minimized` 付きでバックグラウンド起動）。

## ビルド・起動方法

### 開発・実行
```powershell
dotnet build XRiftPhotoOrganizer.slnx
dotnet test XRiftPhotoOrganizer.slnx
dotnet run --project src\XRiftPhotoOrganizer.App
```

### 配布用実行ファイル（単一 EXE）の発行
```powershell
dotnet publish src\XRiftPhotoOrganizer.App\XRiftPhotoOrganizer.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```
生成された `publish\XRiftPhotoOrganizer.exe` をそのまま起動できます。
- バックグラウンドのみで起動する場合: `XRiftPhotoOrganizer.exe --minimized`
- 設定・ログの保存先を指定する場合（ポータブル運用）: `XRiftPhotoOrganizer.exe --data-dir "C:\path\to\data"`

## 設定・ログの保存場所

`%AppData%\XRiftPhotoOrganizer\`
- `settings.json` — アプリ設定
- `history.json` — 最近の整理履歴（最大 300 件）
- `organizer.log` — 動作ログ
