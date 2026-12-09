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

## テスト（まとめて確認する）

```powershell
.\test.ps1          # 全部: 自動テスト → アプリのビルド → 起動の確認
.\test.ps1 -Fast    # Ollama を実際に呼ぶ遅いテスト（約 30 秒）を省く
.\test.ps1 -NoApp   # 自動テストだけ
```

- `Seiton.Tests`（xUnit、`net8.0-windows`）。WinUI に依存しない `Seiton\Services` のソースを `csproj` でリンクして、そのままテストする（internal も見える）。新しい Service を足したら、`Seiton.Tests.csproj` の `Compile Include` に足す。UI（`FolderView`）はテストの対象外で、画面操作で確認する。
- 中身: `BatchRenamerTests`（改名の案・衝突）、`FolderToolsTests`（日付振り分け・空フォルダー・重複）、`AiTests`（中身の取り出し・AI の答えの整形と日付の裏取り。`Category=Ollama` の 1 件は実際に Ollama を呼び、動いていなければ何もせず通る）、`FileOperationsTests`（実際のシェルで、移動・一括改名・ごみ箱への削除と、Ctrl+Z の記録で戻せること）。
- テスト用のファイルは必ず `%TEMP%\seiton-tests\<guid>` に作る（`TempDir`）。プロジェクト内には作らない。ファイル操作のテストは、元に戻す履歴（static）を共有するので `[Collection("FileOperations")]` で 1 つずつ走らせる。
- `test.ps1` は日本語を含むので **UTF-8 の BOM つき**で保存すること（Windows PowerShell 5.1 は BOM が無いと文字化けして構文エラーになる）。
- 過去の不具合を再現するテストを入れてある（UTF-8 の判定で末尾を落として文字化け／拡張子だけの名前 `.txt` を空と判定できなかった）。不具合を直したら、再現するテストを足すこと。

## 構成（`Seiton\` 配下）

- `App.xaml.cs` — 起動。引数のフォルダー、無ければ前回のタブを復元（存在するフォルダーだけ）。`CodePagesEncodingProvider` を登録（Shift_JIS のプレビュー用）。
- `MainWindow`（`MainWindow.Dialogs.cs` に起動時の設定とショートカット一覧のダイアログ）— TabView、Mica、タイトルバーまで拡張。Ctrl+T / Ctrl+W / Ctrl+Shift+T（閉じたタブを開き直す）、タブの右クリック（複製・ほかを閉じる・右側を閉じる）。Ctrl+Tab・Ctrl+1〜9・ドラッグでの並べ替えは TabView 標準。ウィンドウ位置の保存・復元、アイコン（`AppWindow.SetIcon`）。タブの左のアイコン（`TabStripHeader` のボタン）を押すとアプリのメニュー（`BuildAppMenu`: 新しいタブ・閉じたタブを開く・新しいウィンドウ［別プロセス］・起動時に開く場所…・ショートカット一覧・Seiton について・終了）。ボタンの絵は `BitmapImage` が `.ico` を読めないため、`Assets\Seiton-256.png`（`.ico` の 256px のフレームを取り出したもの）を使う。
- `Views\FolderView` — 1 タブ分。ツールバーは 2 段（1 段目: 戻る/進む/上へ/更新・パンくず/アドレス欄・検索、2 段目: 新規作成の分割ボタン、切り取り/コピー/貼り付け/名前変更/削除、並べ替えメニュー、表示メニュー［詳細・大アイコン、ファイル名拡張子、隠しファイル］、プレビュー）、列見出し（クリックで並べ替え）、詳細(ListView)、大・中・小アイコンと一覧(GridView。項目テンプレートと並べ方を `ApplyViewMode` で差し替える)、プレビュー ペイン。
  - `FolderView.xaml.cs` — 移動・履歴、読み込み、`ApplyDiff` による差分更新、検索、F2/コピー/切り取り/貼り付け/削除、ドラッグ＆ドロップ、右クリック、プレビュー。
  - `FolderView.NavTree.cs` — 左ペインのフォルダー ツリー（遅延読み込み、現在のフォルダーとの同期、右クリック、ドロップ先）。
- `Models\FileItem.cs`（一覧の 1 行。`DisplayName` は拡張子を隠す設定を反映した表示名）、`Models\NavNode.cs`（ツリーの 1 ノード）。
- `Services\`
  - `FileSystemService` — フォルダー列挙、検索（再帰・リパース ポイントは辿らない）、ドライブ、ツリー用のサブフォルダー列挙。
  - `ShellNamespace` — スマホ・ネットワークの場所など、通常のパスを持たない場所を `::{GUID}\...` 形式の解析名で列挙（専用 STA スレッド）。ネットワークの場所は `target.lnk` から接続先を解決。
  - `ShellIconWorker` / `IconProvider` — `IShellItemImageFactory` でアイコン・サムネイルを取得（STA スレッド）。拡張子単位でキャッシュ、exe/lnk/フォルダー/ドライブはパス単位。
  - `ShellContextMenu` — `IContextMenu`/2/3 によるエクスプローラーと同じ右クリックメニュー。サブメニュー描画のため `SetWindowSubclass` で転送。「開く」「名前の変更」はアプリ側で横取り。
  - `FileOperations` — `IFileOperation`（コピー・移動・名前変更・ごみ箱への削除）、アプリ自前の元に戻す履歴（Ctrl+Z）、クリップボード読み取り（`CF_HDROP` と Preferred DropEffect）。
  - `ColumnLayout` — 詳細表示の列（名前・更新日時・作成日時・種類・サイズ・拡張子）の幅と表示を全タブで共有・保存。`Changed` イベントで各 `FolderView` が見出しと描画中の行へ反映する。
  - `ContentTypeService` / `ContentTypes` — 中身の種類の判定（Google Magika。NuGet `MagikaNet` 2.0.1、ネイティブ DLL 約 22 MB）。詳細表示の「中身の種類」列（`ColumnLayout.DetectedKey`、既定は非表示。見出しの右クリックで出す）に、表示された行だけ遅延で出す（`RequestContentType`）。注意点: MagikaNet は**パスを渡すと日本語・全角記号の名前のファイルを開けない**ため、先頭 2KB + 末尾 2KB（小さいファイルは全部）を自分で読んで `DetectBytes` に渡す（先頭だけだと 1 割ずれる。実測 1 件 約 2.4 ms）。結果はパス・サイズ・更新日時を鍵に `%LOCALAPPDATA%\Seiton\contenttypes.json` に保存。`NativeResolver.Init()` は呼ばない（自動で初期化され、呼ぶと二重登録で例外）。`IContentTypeDetector` で判定器を差し替えられ、テストは偽の判定器と、実際の Magika（日本語名の png）の両方。
  - 拡張子と中身の食い違い（専用画面は作らず、プレビュー ペインで提案する。`Services\ExtensionMismatchFinder.Check`、`FolderView.ShowContentTypeAsync`）: ファイルを 1 つ選ぶと、プレビュー ペインの見出し（大きい文字）に中身の種類「画像 (png)」を出す（判定が届くまでは登録上の種類。説明と MIME は見出しのツールチップ）。ファイル名は小さく、長ければ中間を省く（`MiddleEllipsis`）。判定の確かさ（％）は利用者に不要なので出さない。代わりに、確かさが 0.9 未満（`ExtensionMismatchFinder.MinScore`）の判定は見出しにせず、登録上の種類のままにする（例: 富士フイルムの動画 `.AVI` は中身が Motion JPEG で、Magika が「jpeg 50%」と迷う）。拡張子の食い違いの提案も同じ 0.9 以上だけ。サイズ・更新日時・場所は、ラベル（小さく灰色）と値（太く大きく）の組（`AddFact`）で、画像（最大高 480）の下に並べる。ペインの幅は 360。背景は一覧より明るい専用の色（`SeitonPreviewBackground`: ライト #FBFCFE）、本文プレビューは白いカード（`SeitonPreviewCard`、角丸の枠つき、`PreviewTextCard`）に入れる。画像・本文・食い違いの欄は、無いときは場所を取らない（`SetPreviewImage` / `SetPreviewInfo`、`PreviewContentType`）。XAML の注意: `PreviewMismatchBar`（InfoBar）を `StackPanel` から出して並べ直し、`ProgressBar` に `CornerRadius` を付けたとき、XamlCompiler がメッセージなしで失敗した（どちらが原因かは未特定。今の形は `StackPanel` に包んだままで `CornerRadius` なし）。拡張子と中身が食い違うときは警告（`InfoBar`）で「拡張子は .pdf ですが、中身は 画像 (png) のようです」と「.png に直す」ボタンを出す（`RenameManyAsync`。Ctrl+Z で戻せる。画面で確認済み）。誤検出を避けるため、中身を確実に判定できた（スコア 0.9 以上）**バイナリ形式だけ**を拡張子と比べ、テキスト系・判定不能は対象外。拡張子のほうも「よく知られた拡張子」か汎用の拡張子（bin・dat・tmp など）のときだけ食い違いとみなす（`.lcthumb` のような知らない拡張子は触らない）。jpg/jpeg、zip と docx/xlsx、exe/dll など同じ形式の別名は `Families` で食い違いにしない。直した名前が既にあるときはボタンを無効にして理由を出す。今後: `ContentReader` の判定への利用（拡張子ではなく中身で読み方を選ぶ）、整理ルール。
  - 位置の名前（`MgcGeo` / `MgcPoi` / `GeoPlaces`）: 座標 → 市区町村と、有名な場所の名前 → 座標を、通信なしで引く。本体は同じ作者の `equinox79/mgc-micro-geocoder`（Rust）で、ここは**その形式（`format.rs` / `poi.rs`）を読む C# 版**（ネイティブ DLL・Rust のビルドは不要）。`MgcGeo` は `Assets\mgc.bin`（国土数値情報 N03 を簡略化した約 2MB。csproj の `Content`）を `GeoPlaces` が最初に使うときに 1 回だけ読む。プレビューの写真・動画の情報欄に、位置情報の上へ「撮影地」（例: 東京都港区。境界付近は「付近」）を出す（`FolderView.ShowMediaMetadataAsync`）。データが無い・壊れているときは出さないだけ。海上・国外は座標だけ。出典・加工表示（`GeoPlaces.Attribution`）は「Seiton について」に出す（**配布するなら必ず出す**。データの由来は mgc の `NOTICE.md`）。`MgcPoi`（約 1.2MB の `mgc-poi.bin`、Wikidata・CC0）は読めるが、使う画面がまだ無いので**アプリには同梱していない**（テストだけ。「地図で開く」や住所検索で使うときに `Assets` へ足す）。
    - Rust 実装と同じ結果を返すことを、`MgcTests` が Rust 実装の出力を固定した正解データ（`Seiton.Tests\TestData\geo-points.txt`・`geo-expected.tsv`・`poi-expected.txt`。座標 4,509 点と POI 58 クエリ）で確かめる。**Rust 側を変えたら C# 側も揃えること**（`MgcPoi.Normalize` など。正規化が違うと引けなくなる）。
    - データの更新手順: mgc リポジトリでデータを作り直す → `scripts/make-golden.ps1` で正解データを作り直す → `mgc.bin` を `Seiton\Assets\` と `Seiton.Tests\TestData\` に、`mgc-poi.bin` を `Seiton.Tests\TestData\` に、正解データ 3 ファイルを `Seiton.Tests\TestData\` に写す → `MgcTests` の件数・年（`MuniCount`・`DataYear`・`Count`）の期待値を更新する。形式のバージョンが変わると読み込みは `null` になる（例外は `TryLoad` が受ける）。
    - 注意: `MgcMuni.Borderline` は「最寄りの境界までが約 100m 以内」（簡略化の誤差の帯域）。誤判定があり得るのはこの帯域だけ。簡略化で消えた小さな島などは該当なしになる（陸地の約 0.3%）。
  - `AppSettings` — JSON 設定（一時ファイル経由で原子的に保存）。表示形式・並べ替え・プレビュー・隠しファイル表示・拡張子を隠すか、など。
- `Assets\` — `Seiton.ico`（exe とウィンドウのアイコン。`csproj` の `ApplicationIcon` と出力へのコピー）、`icon-source.webp`（元画像。作り直し用）。

## 実装上の注意点（ハマりどころ）

- 起動時に開く場所（`AppSettings.StartupMode` = Last［前回の続き。既定］/ Default［ユーザー フォルダー］/ Custom［`StartupFolder`］）。決め方は `Services\StartupPlan.Resolve`（存在しない場所は外し、何も開けなければユーザー フォルダー。テストあり）。設定は「設定画面」（下記）の「起動時に開く場所」。引数でフォルダーを渡したときは設定より優先。
- zip の中身（`Services\ArchiveLister`、`FolderView.FormatArchiveListing`）: .zip / .cbz を選ぶと、プレビュー ペインに「含まれるファイル N 個（展開後 X）」と中のパス・サイズを 300 項目まで出す（展開はしない）。名前の文字コードは zip で違うため、`Encoding.Latin1` で生のバイトを取り、UTF-8 として読めなければ Shift_JIS で読み直す（`DecodeName`。印なしの UTF-8［Mac・Linux 製］と Shift_JIS の両方をテスト）。壊れた・パスワード付きは「中身を読めません」。zip を一覧でフォルダーのように開く機能は未対応。
- ショートカット一覧は「?」（Shift+/）または F1。`MainWindow.HookHelpKey` が TabView の KeyDown で受け、文字を入力する欄（TextBox・AutoSuggestBox など）にフォーカスがあるときは出さない。一覧の中身は `MainWindow.Shortcuts` に書いてあるので、ショートカットを足したら更新すること。
- 配色: Mica の上に白い層が重なって境目が見えにくかったため、一覧とプレビューの背景は `SeitonPaneBackground`（ライト: 灰色 #F3F5F8）、選択行・ホバー行は `ListViewItemBackground*` を `FolderView.xaml` の `ThemeDictionaries` で濃い青灰色に上書き（暗すぎるとの声で、背景は一段薄くした）している。

- 元に戻す（Ctrl+Z）はシェルの取り消し記録を呼べない（「元に戻す」はエクスプローラーの表示部分が出す項目で、フォルダー背景メニューには undo が無い）ため、IFileOperationProgressSink で実際にできたパスを記録する自前のスタックで実装している。対象はコピー・移動・名前変更・新規フォルダー・ごみ箱への削除（ごみ箱の中のパスから元へ移動して戻す）。Shift+Delete とシェルの場所の削除は対象外。
- ListView は F2 / Enter / 文字キーを自分で処理してしまうので、一覧のキーは `PreviewKeyDown` で受ける。Ctrl+V は UserControl のアクセラレーター（空のフォルダーでも効かせるため）。
- エクスプローラーなど外部アプリからのドラッグは `DataView.RequestedOperation` が `None` で届く（形式は `FileDrop` や `Shell IDList Array` で `StorageItems` として読める）。`ChooseOperation` は `None` をコピー・移動とも許可として扱う。これを許可なしと見ると、常にドロップ不可になる。
- ドラッグ中は `OriginalSource` が一覧になるため、ドロップ先は `VisualTreeHelper.FindElementsInHostCoordinates` でポインター位置から行を探す。
- TreeView はデータ モード（`ItemsSource`）。展開済みの子は内部の `TreeViewList`（ListView）に並ぶので、選択・スクロールはそこから行う（`SyncTreeAsync`）。`CanDragItems=False` / `CanReorderItems=False` が必須。
- 一覧のアイコン・サムネイルは表示された行だけ `ContainerContentChanging` で遅延取得。
- 詳細表示の列幅は、見出し（`ColumnHeader`）と各行（テンプレートの Grid）の `ColumnDefinition` を、`ApplyColumnLayout` / `ApplyRowColumns` が実行時に同じ値へ揃える（行は `Loaded` と `ContainerContentChanging` で適用。再利用された行にも当てるため）。全列がピクセル幅（名前は既定 320）で、最後に空の `*` 列を足してあり、最後の列より右は空き（エクスプローラーと同じ）。幅を変えるつまみ（`ColumnGrip`）は各見出しの右端に付く（右へドラッグで広がる）。境目のダブルクリックで、見出しと表示中の項目（文字数の多い 60 件）に合わせた幅にする（`FittingWidth`）。見出しの右クリックで出す列を選ぶ。
- マウスの戻る／進むボタンは、一覧が先にクリックを処理するため `AddHandler(PointerPressedEvent, ..., handledEventsToo: true)` で受ける。
- 大・中アイコンはサムネイル、小アイコン・一覧・詳細はアイコンを取得する（`ContainerContentChanging` で表示モードを見て分ける）。一覧（`ViewMode.List`）は `ItemsWrapGrid` を縦詰めにし、横スクロールだけを有効にしている。
- 隠し・システム フォルダーは一覧では半透明で出し、ツリーには出さない。ただし表示中のフォルダーへ向かう途中の隠しフォルダー（例: `AppData`）だけは、ツリーの選択が現在地とずれないよう加える（`EnumerateSubfolders` の `alsoInclude`。別の場所へ移動して再読み込みすると消える）。「隠しファイルを表示」をオフにすると一覧からも除く（`Filter`。既定はオン）。名前が「.」で始まる項目（.git・.android など。Windows の隠し属性とは別）は、「ドットファイルを表示」（`AppSettings.ShowDotFiles`。「表示」メニューと設定画面。既定はオン）で一覧から除ける（`Filter` の `_showDotFiles`）。左のツリーには効かない。
- `TabView` は `VerticalAlignment="Stretch"` を明示すること。既定のままだと高さが中身の大きさで決まり、タブが 2 つ以上のときに一覧がウィンドウの途中で終わる。
- 拡張子を隠す設定（`FileItem.HideExtensions`）は全ファイルが対象（エクスプローラーのように登録済みの種類だけではない）。名前変更は基本名だけを編集し、確定時に元の拡張子を付け直す。
- `SplitButton.Click` はイベント引数が `SplitButtonClickEventArgs`（通常の `Button` と型が違う）。
- パンくずは `BreadcrumbBar` ではなく、`SetCrumbs` が項目ボタンと「>」ボタンを `StackPanel`（`ScrollViewer` 内）に並べる自前の実装。`BreadcrumbBar` の区切りは押せないため。「>」は `ShowCrumbMenuAsync` でその場所のサブフォルダー（「PC」はドライブ）を `MenuFlyout` で出して移動する（現在通っている枝は太字、300 件まで）。長いパスは `BreadcrumbPanel.SizeChanged` で右端（現在地）へスクロールする。
- 画面操作で確認したショートカット: Alt+↑（上へ）、F4・Ctrl+L・Alt+D（アドレス欄）、Ctrl+A、Ctrl+Shift+I（選択の切り替え）。
- お気に入り・履歴: ツリーの一番上に「お気に入り」（見出し。常に出す）とそのフォルダー、区切り線、「履歴」、デスクトップ以降の順に並べる。「ホーム」は出さない。見出しを押すと畳む・開く（`Favorites.Collapsed`、設定 `FavoritesCollapsed`、全タブ共通）。お気に入りの下にはツリーを作らず（矢印なし）、押して移動すると下のふつうのツリー（PC 以下）が現在地まで開く。ドライブ（F:\ など）も登録でき、一覧のドライブの行を見出しへドラッグする（ドライブだけのドラッグは Link 専用で、見出し以外では受けない。`_draggingDrives`）。名前は「ラベル (F:)」（`DriveDisplayName`）。型・種類は `NavNodeKind.History` / `FavoriteHeader` / `FavoriteHint` / `Favorite` / `FavoriteEnd`、`RebuildFavoriteNodes`（`NavNodeKind.History` / `FavoriteHeader` / `FavoriteHint` / `Favorite`、`RebuildFavoriteNodes`）。見出し・案内は押しても移動せず（`IsFavoriteSection`）、フォルダーをドラッグして落とすと登録する（`TryFavoriteDragOverAsync` / `TryFavoriteDropAsync`。ドラッグ操作は自動操作で確かめられないため手で試すこと）。保存と共有は `Services\HomeService.cs` の `Favorites` / `FolderHistory`（static。`Changed` で全タブへ反映、設定は `AppSettings.Favorites` / `History`）。
  - 履歴は仮の場所 `FolderView.HistoryPath`（`"seiton:history"`）。`IsVirtual` が PC と履歴を束ねる（新規作成・貼り付け・監視・検索・上へ・ドロップを無効にする判定）。`NormalizePath` は `Path.GetFullPath` が `:` で例外になるため履歴をそのまま通す。
  - 通常のフォルダーの読み込みに成功するたびに `FolderHistory.Record`（同じフォルダーは先頭へ、200 件まで）。一覧は `BuildHistoryItems`（今は無いフォルダーは出さない。記録は残す）。開いた日時は「更新日時」の列（見出しは「開いた日時」に差し替え）、親フォルダー名は `Location`。列見出しで並べ替えるまでは新しい順（`_historySorted`）。
  - お気に入りの見分け: お気に入りのフォルダーは 12px 字下げして右に小さな星（`NavNode.Indent` / `StarVisibility`）を付け、最後に区切り線の行（`NavNodeKind.FavoriteEnd`。押しても移動しない）を挟んで、ほかの場所と区別する。0 件の案内は「フォルダーをドラッグ / Ctrl+D で登録」。
  - お気に入りの追加・解除は Ctrl+D（`ToggleFavorite`。結果は状態欄に出す）。ツールバーの星ボタンは置かない（常時表示のツリーだけで足りるため、利用者の希望で削除）。ツリーのお気に入り・履歴の右クリックはシェルのメニューではなく自前（`ShowHomeNodeMenu`: 開く・上へ/下へ・外す）。履歴の一覧の右クリックも自前（`ShowHistoryMenu`）。
- 重複ファイルの検出（整頓機能の最初の一歩）: 2 段目のツールバーの「整頓」ドロップダウン（`TidyButton`）の「重複ファイルを探す」で、表示中のフォルダー（サブフォルダー込み）を `Services\DuplicateFinder`（サイズ → 先頭 64KB のハッシュ → 全体の SHA-256）で調べ、仮の場所 `FolderView.DuplicatesPath`（`"seiton:duplicates"`）に組ごとに並べる。「種類」の列は「整理案」（残す／ごみ箱へ）になり、不要なコピーを自動で選択する。Delete（ごみ箱・Ctrl+Z で戻せる）で送ると `PruneTidyResult` が一覧から外す。F5 で探し直し。上へ＝探したフォルダー（`_scanRoot`）へ戻る。
  - 空フォルダーの検出も同じ「整頓」メニュー（「空フォルダーを探す」）。`Services\EmptyFolderFinder` が、ファイルが 1 つも無いフォルダー（空フォルダーだけの入れ子も含む）を探し、入れ子は一番上の 1 つだけを `EmptyFoldersPath`（`"seiton:empty"`）に出す。`desktop.ini`・`Thumbs.db`・`.DS_Store` だけなら空扱い。隠し・システム・リパース ポイント・まとまったフォルダー（`DuplicateFinder.IsBundle`）・読めないフォルダーは「空ではない」とみなして触らない。探したフォルダー自身は出さない。
  - 日付で振り分け（「整頓」メニューの「年ごと」「年月ごと」）: `Services\DateSorter` が、フォルダー直下のファイル（ファイルを選んでいればその選択だけ。サブフォルダー・隠し・システム・`desktop.ini` 等は対象外）を、更新日時の `2026` または `2026-12` のフォルダーへ移す案を作る。案は仮の場所 `DateSortPath`（`"seiton:bydate"`）に「整理案」列（`→ 2026-12`）つきで出し、何も動かさない。ツールバーに出る「この案で実行」（`ApplyPlanButton`）を押すと `FileOperations.MoveToFoldersAsync`（行き先ごとに 1 つの IFileOperation、行き先フォルダーは無ければ作る）で移す。Ctrl+Z は 1 回で全部を戻し、その操作で作った空のフォルダーも消す。案の中で年／年月を切り替え可（`_sortMode`）。名前の衝突はシェルの確認ダイアログに任せる。
  - 名前の一括変更（「整頓」メニューの「名前の一括変更…」。`Views\FolderView.BatchRename.cs`）: 選択した項目（無ければ表示中の全項目）の案を、ダイアログではなく一覧の中に出す（Mac 版 Seiton のリネーム モードと同じ作り）。仮の場所 `RenamePath`（`"seiton:rename"`）で、名前の列は元の名前のまま、名前の右に「変更案」の列（`ColumnLayout` の `ProposalKey`。この画面だけ出る。`FolderView.IsColumnVisible` が出し分けるので、列の表示設定の保存・見出しの右クリックの項目には含めない。並べ替えはしない。`FileItem.Proposal`）に新しい名前、「整理案」の列は 改名／変わりません／✕ 理由。詳細表示の列は名前の次に変更案が入ったため、見出しと行テンプレートの `Grid.Column` は 1 つずつずれている（添え字は `ColumnLayout.All` と一致させること）。変わる行は最初から選択され、選択した行だけがツールバーの「N 件を改名」（`ApplyPlanButton`。日付振り分けと共用）で実行される。やり方と文字はツールバーの 3 段目（`RenameBar`）で変えると案がその場で作り直される（`RenameOptions_Changed`）。`RenameModeBox` の項目の並びは `RenameMode` の定義順に揃えること（添字で変換している）。やり方は「文字を置き換える」「(1)・- コピーを取り除く」「先頭に更新日時を付ける」「名前を決めて連番」。案は `Services\BatchRenamer.Plan` が作る（拡張子は変えない）。使えない文字・空の名前・案どうしや既存の項目との名前の衝突は `Problem` を付けて実行から外す（変わらない項目は衝突の相手としては数えず、「すでにある名前」と出す）。実行は `FileOperations.RenameManyAsync`（1 回の IFileOperation）で、Ctrl+Z は 1 回で全部戻す。
  - 中身を読んで名前を付ける（AI。試作）: 名前の一括変更のやり方の 1 つ（`RenameMode.Ai`）。ローカルの Ollama（`http://localhost:11434`、モデルは `OllamaClient.Model` = `qwen2.5:3b`。ファイルの中身は PC の外へ出さない）に、`Services\ContentReader` が取り出した冒頭 1,500 文字を渡して名前を考えさせる（`Services\AiNamer`）。読めるのはテキスト系（UTF-8 / UTF-16 / Shift_JIS を判定）と docx・pptx・xlsx。PDF・画像は読めず「✕ 中身を読めません」。1 件ずつ順に処理し、1 件終わるたびに一覧へ反映する（`StartAiNaming` / `RefreshRenameList(keepSelection: true)`。利用者が外した選択は崩さない）。結果は `_aiNames` に覚え、別のやり方に切り替えても再処理しない。Ollama が無い・モデルが無いときは状態欄に理由を出す。
    - 実測（Core i7-10610U・メモリ 16GB・GPU なし）: モデルの初回読み込み約 20 秒、その後は 1 件 2〜15 秒。
    - 小さなモデルの作り話を、コードで防いでいる: 先頭の日付は中身に書かれているときだけ残す（`DropUnsupportedDate`）。使えない文字や「日付」「yyyy」のような書式の置き場所が混じる答えは捨て、元の名前のまま（変更なし）にする（`Clean`）。それでも 3B は、書かれていない会社名（例: 「ABC」）を足したり、参加者の個人名を相手先にしたりする。精度を上げるなら大きいモデル（Qwen3-4B など）か、答えの検証を足す。
    - UTF-8 の判定で「末尾を数バイト落とす」処理が文字の途中で切れて失敗し、Shift_JIS として読んで文字化けした不具合があった（今は上限で切ったときだけ落とす）。モデルは化けた文字から元の名前を返すので、`Untitled` が `Untitled` のままになる症状で気づいた。
  - 重複・空フォルダー・日付振り分けの結果の画面は `IsTidyResult(path)` で共通に扱う（`SelectTidyCandidates` で候補を自動選択、`StartTidyScan` で探索、`PruneTidyResult` で削除後の掃除）。どちらも仮の場所なので `IsVirtual` 扱い。
  - 残す側の優先順位は `KeepOrder`（「(1)」「- コピー」付きの名前でない → 浅い場所 → 短いパス → 古い）。対象外は 0 バイト、隠し・システム、リパース ポイント、プロジェクト等のまとまったフォルダー（`.git`・`node_modules`・`package.json`・`*.sln` などを含む。探したフォルダー自身は対象）。
  - 勝手には消さない（選択を Delete したときだけ。確認ダイアログは無いが、ごみ箱経由で元に戻せる）。
- `StartWatching` は通常のフォルダーのみ。シェルの場所（`::` で始まるパス）は監視・検索・新規フォルダー・テキスト プレビューを無効にしている。

## 動作確認の方法と、必ず守ること

- 自分でビルドした署名なしの exe は Smart App Control に実行を拒否される。このPCでは Smart App Control をオフにして動かしている。

アプリは画面操作で確認してきた（スクリプトで SendKeys / mouse_event を送り、CopyFromScreen で撮影）。

- **入力を送る前に、前面のウィンドウが Seiton であることを `GetForegroundWindow` で確認し、違えば中止すること。** 過去に Seiton を前面に出せないままキー入力を送り、別のアプリへ届いた事故があった（Alt キー押下 → `SetForegroundWindow` → 確認、の順で前面化できる）。
- テスト用のファイル・フォルダーは、作業フォルダー（プロジェクト内）ではなく、一時ディレクトリに作ること。誤ってプロジェクト内に作る事故があった。
- 削除系のテストは、対象のパスを必ず確認してから行う（過去に親フォルダーへ移動してしまい、スクリーンショットをごみ箱へ送った）。
- 右クリックメニューを開いたままだと、スクリプトがブロックされる。

## 状態

方針: まずファイラーとして日常使いできることを優先し、「整頓」機能はその後に足す。

完成済み: アイコン、右クリックメニュー、F2・コピー・切り取り・貼り付け・削除・ドラッグ＆ドロップ、並べ替え（列見出し＋メニュー）、表示形式（詳細・大/中/小アイコン・一覧）、検索（絞り込み＋サブフォルダー）、プレビュー ペイン、設定の保存、フォルダー ツリー、ネットワークの場所、ツールバーの操作ボタン、新規作成（フォルダー・テキスト・Markdown）、隠しファイル／ファイル名拡張子の表示切り替え、タブの右クリックと Ctrl+Shift+T、Ctrl+Z、アプリのアイコン。
ツールバー・新規作成・並べ替え・隠しファイル・拡張子・タブ・Ctrl+Z・表示形式・詳細表示の列（追加・幅のドラッグ・ダブルクリックで自動調整）・マウスの戻るボタンは画面で試して問題なし。

未確認・未対応:
- スマホ（ポータブル デバイス / Pixel 8）は、実機をつないでの確認がまだ。仕組みはごみ箱（シェルの名前空間）で検証済み。
- ツリーへのドラッグ＆ドロップ、一覧内のフォルダーへのドラッグ、Seiton からエクスプローラーへのドラッグは未検証。エクスプローラーから Seiton へのドラッグ＆ドロップは確認済み。スクリプトの `mouse_event` によるドラッグでは Seiton 側でドラッグが始まらず（一覧内でも同じ）、自動操作では確かめられなかったため、手で試すこと。
- Ctrl+X → フォルダーへ移動して貼り付け、Alt+Enter（プロパティ）、Shift+Delete（確認ダイアログのあと完全削除）は画面操作で確認済み。
- 設定画面（`MainWindow.Dialogs.cs` の `ShowSettingsAsync`。左上のアイコンのメニュー「設定…」か Ctrl+,）: 設定項目はここに集める。今は 起動時に開く場所、表示（隠しファイル・拡張子・プレビュー）、AI のモデル（`AppSettings.AiModel` → `OllamaClient.Model`）、ショートカット一覧と設定フォルダーへのリンク。保存すると `FolderView.ApplySettingsToAllTabs` で開いているタブへ反映する。設定を足したら、ここに項目を足すこと（表示形式・並べ替え・列・タブなど、操作の途中で変わるものは従来どおり画面側で保存）。画面で確認済み（ダイアログの表示まで。保存して反映するところは未確認）。
- アイコン表示のグループ化（大・中・小アイコン。「表示」メニュー›「グループ化」で なし／種類。`AppSettings.GroupBy`）: ImageGlass のような見出し付き（「画像 ［748］」のように、短い統一ラベル＋件数バッジ。見出しを押すと畳む・開く。フォルダーは先頭、あとは画像・動画・音声・PDF・文書・表計算・プレゼン・アーカイブファイル・スクリプト・コード・アプリ・フォント・その他の順）。分類は `Services\FileCategories.Of`（拡張子で決める。中身の判定は遅延なので使わない。テストあり）。`_items`（並べ替え・絞り込み済みの平らな一覧）が元で、`SyncGroups` が `FileGroup`（`Models\FileGroup.cs`。`ObservableCollection<FileItem>`）へ差分で振り分ける（`ApplyDiff` を再利用。`Items_CollectionChanged` で変更をまとめて 1 回だけ組み直す）。`GridView` は `CollectionViewSource`（`IsSourceGrouped`）につなぐ（`BindGrid`）。詳細・一覧・仮の場所（PC・履歴・整頓の結果）は対象外（`GroupingActive`）。ハマりどころ: ① グループ化した一覧の `ItemsPanel` は `ItemsWrapGrid`（`GroupHeaderPlacement="Top"`、`ItemWidth`/`ItemHeight` を表示形式ごとに固定。`GroupPanelFor`）。これなら見出し付きでも仮想化され、`ContainerContentChanging` も来るので、サムネイル・アイコンはふつうの一覧と同じ経路で取る。（以前は `StackPanel`＋`GroupStyle.Panel` の `VariableSizedWrapGrid`＝仮想化なしで作り、ダウンロード［1,942 項目］の表示に約 9 秒かかった。計測: 列挙 0.2 秒・グループ分け 0.15 秒・コンテナ作成 約 9 秒。`ItemsWrapGrid` にして 約 0.7 秒。`ItemsStackPanel` はグループ内が 1 列になるので使わない。）② 見出し（`GroupStyle.HeaderTemplate`）は、色つきの丸いボタン（`SeitonGroupHeaderBackground`）に「種類名（太字）＋ N 項目」。全幅に伸ばそうと `GroupStyle.HeaderContainerStyle` を `BasedOn="{StaticResource DefaultGridViewHeaderItemStyle}"` で足すと、起動時に XAML の例外でアプリが落ちた（そのキーは無い）ので、伸ばしていない。③ 1 つ分の大きさを固定しているのは、名前が 1 行か 2 行かで高さが変わるとスクロール位置がずれたため。未確認: 畳む・開くの操作、選択やキー操作、ドラッグ、スクロール位置の安定。
- 汎用アイコンの置き換え（`FolderView.ApplyBadge`、`FileItem.SetBadge`）: シェルが白紙の汎用アイコンを返した種類（XCF・WINMD など、登録の無い拡張子）は、拡張子の文字（5 文字まで。長ければ先頭 4 文字＋…）と分類の色（`FileCategories.ColorOf`）の札を、アイコンの上に重ねる（大・中は文字入り、小・詳細は色だけの角丸）。汎用かどうかは、**シェルが返した絵のピクセルを、登録の無い拡張子の空ファイル（`%TEMP%\seiton-probe\probe.seitonprobe`）の絵と比べて**決める（`IconProvider.IsGenericAsync`。レジストリの登録有無で決めると、`.txt` など普通の種類まで汎用扱いになったためやめた）。拡張子で分類できない（その他）ときだけ、中身の判定（Magika、0.9 以上）で色を決め直す（`RefineBadgeAsync`）。XAML の落とし穴: `x:Bind` で、そのテンプレートの型に無いプロパティ（`NavNode` のテンプレートに `BadgeBrush` など）を指すと、XamlCompiler がメッセージなしで失敗する。`Replace` で複数のテンプレートに同じ断片を入れるときは、対象を確かめること。
- プレビュー ペインの「名前の提案」（`Views\FolderView.PreviewRename.cs`、`PreviewRenameHost`）: 通常のフォルダーでファイルを 1 つ選ぶと、(1) 「(1)」「- コピー」付きの名前ならその場で「コピーの印を取り除く」案、(2) 中身を読める形式（`ContentReader`）なら「中身から名前を考える」ボタン（Ollama。押したときだけ考える。結果は `_previewAiNames` に覚える）を出す。案は札（見出し・新しい名前・「この名前に変更」）で、押すと `FileOperations.RenameManyAsync`（Ctrl+Z で戻せる）。使えない案（衝突・使えない文字）は理由を出す。実測（gemma4:e4b）: 請求書のテキストで 2026-11-30_株式会社サンプル商事_請求書.txt（約 2.5 分）。**既定のモデル `qwen2.5:3b` がこの PC の Ollama に入っていない**（入っているのは gemma4:e4b・qwen3.5:9b・qwen2.5vl:7b）ので、使うには `ollama pull qwen2.5:3b` か、設定画面でモデルを変える。注意: ペインの札の色に、`FolderView` の `Resources` にだけある色（`SeitonPreviewCard` など）をコードの `Application.Current.Resources` から引くと KeyNotFound になり、例外が握りつぶされて何も出ない。コードからはシステムの色（`CardBackgroundFillColorDefaultBrush` など）を使う。
- プレビューの安全対策（`Services\ZoneInfo`、`UpdatePreviewAsync`）: プレビューは、ファイルを読み解く部品（サードパーティ製のシェル拡張がサムネイルを作る、画像のデコードなど）にファイルを渡す。Magika の点数で止める案は、機械学習の推測で細工されたファイルに騙されるため採らなかった。代わりに (1) ネットから取得した印（NTFS の代替ストリーム `Zone.Identifier` の `ZoneId` が 3 以上）があるファイルは、画像・テキスト・zip の一覧だけ出し、動画・PDF などシェルのサムネイルは出さない（「ネットから取得したファイルのため、プレビューを出していません」。プロパティの「許可する」で解除できる）、(2) 30MB を超える画像はデコードしない（`PreviewImageLimit`）、1GB を超えるファイルはシェルのサムネイルに渡さない（`PreviewShellLimit`）。一覧のサムネイル（大・中アイコン）には、この制限をかけていない（エクスプローラーも一覧のサムネイルは出す）。今後の選択肢: サムネイルの取得を別プロセスにする（落ちても本体に影響しない）。
- 左ペイン（ツリー）の幅は右端のつまみ（`NavSplitter`、`ColumnGrip` を流用）で変えられ、`AppSettings.NavPaneWidth`（140〜600）に保存。ツリーの行はダブルクリックで開閉（`NavTree_DoubleTapped`）。未確認（画面で試していない）: ダブルクリックでの開閉、お気に入りの見出しの開閉、ペイン幅と列幅のドラッグ、ドライブのドラッグ登録。手で試すこと。
- 「並べて表示」「コンテンツ」の表示形式、「新規作成」のショートカット等、ホーム（ピン留め・最近使った項目）、2 ペインは未対応。
- シェルの場所のタブは、次回起動時に復元されない。
- ごみ箱の中身は名前が元のフルパスで出る。
- Ctrl+Z はシェルの場所の削除と Shift+Delete（完全削除）を戻せない。
- タスクバーとタイトルバーでのアイコンの見え方（小さいサイズで波紋がつぶれないか）は未確認。

ロードマップ（2026-12 に決定。「整頓」を先に入れ、ファイラーの穴埋めはその後）:
- 整頓: ① 済: 重複ファイル・空フォルダー ② 済: 日付ごとの振り分け（更新日時で `2026` / `2026-12` へ。実行前に一覧で確認、Ctrl+Z で戻せる。撮影日・作成日の選択とサブフォルダー込みは未対応）③ 済: 名前の一括変更（置換・コピー表記の除去・日付の付与・連番。一覧の中で案を確認し、選んだ行だけ実行。試作: 中身を読んで名前を付ける（ローカル LLM。テキスト・Office 文書のみ。PDF・OCR・大きいモデルは未対応）。案の文字を直接書き換える機能・確度の表示・正規表現・大文字小文字の変換は未対応）④ ルールによる整理（画面で作る方式を先に、試し実行つき）⑤ 整理の履歴（まとめて元に戻す）
- ファイラーの穴埋め: 名前の衝突ダイアログ（置換/スキップ/両方残す）、ごみ箱の元の場所と復元、フォルダーごとの並べ替え記憶、ZIP の圧縮・展開、ピン留めのドラッグ登録・並べ替え、進捗と中止、並べて表示・コンテンツ表示、詳細表示のグループ化
- 探す力: 中身の検索とフィルター、スペースでクイック プレビュー、カラー タグ
設計の参考: 同じ作者の `equinox79/refile_factory`（Rust + Tauri。中身を読んで改名・振り分けする常駐アプリ）。取り込みたい考え方は、(1) 重複と空フォルダーを見つけて削除候補にする（ごみ箱へ送るだけ、確認してから）、(2) 実行前に一覧で確認し、履歴に残して元に戻せる、(3) 整理ルール（例: 請求書は書類›請求書›{年}へ）、(4) ドライバーなどのまとまったフォルダーには手を付けない。言語が違うのでコードは流用せず、整頓機能はファイラーの選択範囲・右クリックへの操作として足す。
- 写真・動画のメタデータ（Services\MediaMetadata、FolderView.ShowMediaMetadataAsync）: MetadataExtractor 2.9.3（純粋な .NET。シェル拡張を通さないので、ネットから取得した印のあるファイルにも使える）で、画像（jpg・png・gif・bmp・webp・tif・heic・avif）と動画（mp4・mov・m4v・3gp）を選ぶと、プレビュー ペインの情報欄に 寸法・撮影日時・カメラ・レンズ・露出・動画の長さ・ソフトウェア・位置情報（緯度, 経度。EXIF の GPS か、動画の ISO 6709）・PNG のテキスト（生成 AI のプロンプトなど）を、読めたものだけ後から足す。読めなければ何も出さない。テストは手作りの PNG（tEXt つき）。位置情報の上に「撮影地」（市区町村。`GeoPlaces.Describe`、通信なし）を出す。未対応: 動画の解像度・フレームレート、「地図で開く」、住所の検索（国土地理院。押したときだけ通信する案）、撮影地での振り分け（`MgcGeo.Lookup` で都道府県・市区町村のフォルダーへ。整頓の候補）。
- グループ化に「更新日時」を追加（AppSettings.GroupBy = Modified。Services\DateGroups.Of。エクスプローラーと同じ 今日・昨日・今週・先週・今月・先月・今年に入って（今月は含めず）・かなり前。週の始まりは OS の設定。キーは新しい順。フォルダーも日付で分け、種類のときのように先頭へ集めない）。
