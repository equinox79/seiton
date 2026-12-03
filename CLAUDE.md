# Seiton（WinUI 3 製のネイティブ エクスプローラー クローン）

Windows 11 向けのファイル管理アプリ。エクスプローラーの操作感をそのまま再現するのが土台で、
最終的には「整頓」機能（日付ごとの振り分け、重複検出、ルールによる自動整理）を足す構想。
ユーザーは日本語で話すので、返答・UI 文言・コード内コメントは日本語。

## ビルドと起動

- 対象: WinUI 3 / Windows App SDK 1.6.250205002、アンパッケージ・自己完結、.NET 8（`net8.0-windows10.0.19041.0`, `win-x64`）
- 必要なもの: .NET 8 SDK（Visual Studio は不要）
- `nuget.config` で nuget.org だけを使う設定にしてある（ユーザー側のグローバル設定に存在しないローカル ソースがあり NU1301 になったため）。消さないこと。

```powershell
dotnet build D:\tools\seiton\Seiton -nologo -v q
& "D:\tools\seiton\Seiton\bin\Debug\net8.0-windows10.0.19041.0\win-x64\Seiton.exe"   # フォルダーのパスを引数にするとそのフォルダーだけ開く
```

- 起動中は exe がロックされ再ビルドできない。先に `CloseMainWindow()` で閉じる（設定が保存される）。
- 設定は `%LOCALAPPDATA%\Seiton\settings.json`（表示形式・並べ替え・プレビュー・ウィンドウ位置・タブ）。

## 構成（`Seiton\` 配下）

- `App.xaml.cs` — 起動。引数のフォルダー、無ければ前回のタブを復元（存在するフォルダーだけ）。`CodePagesEncodingProvider` を登録（Shift_JIS のプレビュー用）。
- `MainWindow` — TabView、Mica、タイトルバーまで拡張。Ctrl+T / Ctrl+W。ウィンドウ位置の保存・復元。
- `Views\FolderView` — 1 タブ分。ツールバー、パンくず/アドレス欄、検索、列見出し（クリックで並べ替え）、詳細(ListView)/大アイコン(GridView)、プレビュー ペイン。
  - `FolderView.xaml.cs` — 移動・履歴、読み込み、`ApplyDiff` による差分更新、検索、F2/コピー/切り取り/貼り付け/削除、ドラッグ＆ドロップ、右クリック、プレビュー。
  - `FolderView.NavTree.cs` — 左ペインのフォルダー ツリー（遅延読み込み、現在のフォルダーとの同期、右クリック、ドロップ先）。
- `Models\FileItem.cs`（一覧の 1 行）、`Models\NavNode.cs`（ツリーの 1 ノード）。
- `Services\`
  - `FileSystemService` — フォルダー列挙、検索（再帰・リパース ポイントは辿らない）、ドライブ、ツリー用のサブフォルダー列挙。
  - `ShellNamespace` — スマホ・ネットワークの場所など、通常のパスを持たない場所を `::{GUID}\...` 形式の解析名で列挙（専用 STA スレッド）。ネットワークの場所は `target.lnk` から接続先を解決。
  - `ShellIconWorker` / `IconProvider` — `IShellItemImageFactory` でアイコン・サムネイルを取得（STA スレッド）。拡張子単位でキャッシュ、exe/lnk/フォルダー/ドライブはパス単位。
  - `ShellContextMenu` — `IContextMenu`/2/3 によるエクスプローラーと同じ右クリックメニュー。サブメニュー描画のため `SetWindowSubclass` で転送。「開く」「名前の変更」はアプリ側で横取り。
  - `FileOperations` — `IFileOperation`（コピー・移動・名前変更・ごみ箱への削除）、アプリ自前の元に戻す履歴（Ctrl+Z）、クリップボード読み取り（`CF_HDROP` と Preferred DropEffect）。
  - `AppSettings` — JSON 設定（一時ファイル経由で原子的に保存）。

## 実装上の注意点（ハマりどころ）

- 元に戻す（Ctrl+Z）はシェルの取り消し記録を呼べない（「元に戻す」はエクスプローラーの表示部分が出す項目で、フォルダー背景メニューには undo が無い）ため、IFileOperationProgressSink で実際にできたパスを記録する自前のスタックで実装している。対象はコピー・移動・名前変更・新規フォルダー・ごみ箱への削除（ごみ箱の中のパスから元へ移動して戻す）。Shift+Delete とシェルの場所の削除は対象外。

- ListView は F2 / Enter / 文字キーを自分で処理してしまうので、一覧のキーは `PreviewKeyDown` で受ける。Ctrl+V は UserControl のアクセラレーター（空のフォルダーでも効かせるため）。
- ドラッグ中は `OriginalSource` が一覧になるため、ドロップ先は `VisualTreeHelper.FindElementsInHostCoordinates` でポインター位置から行を探す。
- TreeView はデータ モード（`ItemsSource`）。展開済みの子は内部の `TreeViewList`（ListView）に並ぶので、選択・スクロールはそこから行う（`SyncTreeAsync`）。`CanDragItems=False` / `CanReorderItems=False` が必須。
- 一覧のアイコン・サムネイルは表示された行だけ `ContainerContentChanging` で遅延取得。
- 隠し・システム フォルダーは一覧では半透明で出し、ツリーには出さない。
- `StartWatching` は通常のフォルダーのみ。シェルの場所（`::` で始まるパス）は監視・検索・新規フォルダー・テキスト プレビューを無効にしている。

## 動作確認の方法と、必ず守ること

- 自分でビルドした署名なしの exe は Smart App Control に実行を拒否される。このPCでは Smart App Control をオフにして動かしている。

アプリは画面操作で確認してきた（スクリプトで SendKeys / mouse_event を送り、CopyFromScreen で撮影）。

- **入力を送る前に、前面のウィンドウが Seiton であることを `GetForegroundWindow` で確認し、違えば中止すること。** 過去に Seiton を前面に出せないままキー入力を送り、別のアプリへ届いた事故があった（Alt キー押下 → `SetForegroundWindow` → 確認、の順で前面化できる）。
- テスト用のファイル・フォルダーは、作業フォルダー（プロジェクト内）ではなく、一時ディレクトリに作ること。誤ってプロジェクト内に作る事故があった。
- 削除系のテストは、対象のパスを必ず確認してから行う（過去に親フォルダーへ移動してしまい、スクリーンショットをごみ箱へ送った）。
- 右クリックメニューを開いたままだと、スクリプトがブロックされる。

## 状態

完成済み: アイコン、右クリックメニュー、F2・コピー・切り取り・貼り付け・削除・ドラッグ＆ドロップ、並べ替え、詳細/大アイコン、検索（絞り込み＋サブフォルダー）、プレビュー ペイン、設定の保存、フォルダー ツリー、ネットワークの場所。

未確認・未対応:
- スマホ（ポータブル デバイス / Pixel 8）は、実機をつないでの確認がまだ。仕組みはごみ箱（シェルの名前空間）で検証済み。
- ツリーへのドラッグ＆ドロップ、Ctrl+X、Shift+Delete、Alt+Enter、エクスプローラー相互のドラッグは未検証。
- シェルの場所のタブは、次回起動時に復元されない。
- ごみ箱の中身は名前が元のフルパスで出る。

構想（まだ着手していない）: 日付ごとの振り分け、重複ファイル検出、ルールによる自動整理。
