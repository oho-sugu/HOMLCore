# HOML 文書のリンク遷移

HOMLCore 0.2.0 の `DocumentManager` は、入力から発生するリンク要求と、ホストが明示的に呼ぶ文書構築を別の入口で扱う。単体ビューアは従来の文書内遷移を使え、OrthoClient はリンクの処理方法と文書を表示するタイミングを決められる。

## 単体ビューア

`Standalone` は既定値。マークアップ中の `link` を選ぶと、相対 `href` は実際の発生元文書の URI を基準に解決される。`target` の省略または `_blank` は新規 Container を作り、`_self` と未知の値は既存 Container を使う。新規 Container には `ResolvePlacement` と `DefaultHistoryLimit` が適用される。

```csharp
manager.NavigationPolicy = LinkPolicy.Standalone;
await manager.OpenAsync(null, "https://example.org/scene.homl", OpenMode.blank);
```

既定遷移は `Cube404` と `CubeError` が設定されていれば対応する HTTP エラーを表示できる。設定がない場合は失敗として扱う。既存の `open` メソッドも利用できる。

## OrthoClient とホストによる遷移

入力を有効にする前に、`NavigationPolicy` を `HostRequired` に設定し、拒否を既定とする `ResourceProvider` と単一の `NavigationHandler` を登録する。ResourceProvider は取得を拒否する場合に例外を返す。URI の許可リスト、所有セッションと世代、認証、外部 URL の扱いはホスト側で判断する。ホストは `SourceDocument` から所有情報を引き、`RawHref` と `RawTarget` を入力として検証する。

```csharp
manager.NavigationPolicy = LinkPolicy.HostRequired;
manager.ResourceProvider = ReadAllowedResourceAsync;
manager.NavigationHandler = contentRouter;
// Enable beam or other host input after installing the policies.
```

`HostRequired` のリンク選択はハンドラーを待つ前に消費される。空の `href`、拒否、取消、失敗でも通常のクリックや JavaScript に配送されない。リンクのないエンティティは従来どおり通常クリックを受け取り、Beam からの JavaScript 配送には引き続きホストの許可が必要。`HostRequired` が制御するのはリンク遷移で、モデル・テクスチャ等の取得は `ResourceProvider` の設定で制御する。

| ハンドラーの結果 | Standalone | HostRequired |
| --- | --- | --- |
| 未登録 | 既定遷移を 1 回実施 | `Denied` |
| `UseDefault` | 発生元が有効な場合だけ既定遷移を 1 回実施 | `Denied` |
| `Handled` | ホスト処理で完了 | ホスト処理で完了 |
| `Denied`、`Cancelled`、`Failed` | 既定遷移なし | 既定遷移なし |
| 例外 | 取消例外は `Cancelled`、その他は `Failed` | 同左 |

`HomlLinkRequest` には読み取り専用の `SourceDocument`、`SourceEntityId`、`BaseUri`、`RawHref`、`RawTarget`、`RequestId` がある。`BaseUri` は発生元の絶対 URI、`RawHref` は解決前の値、`RawTarget` は未指定なら `null`。未知の値はホストにそのまま渡る。ID のないエンティティでも発生元の有効性を確認して要求する。ハンドラーは渡された取消トークンとセッションの状態を確認し、処理済みの場合に `Handled` を返す。発生元の終了後に遅れて返った `UseDefault` は既定遷移を起こさない。

## 準備・設定・確定

```csharp
public UniTask<PreparedDocument> PrepareMarkupAsync(
    string markup, Uri baseUri, Document source = null,
    OpenMode mode = OpenMode.blank, object parameter = null,
    CancellationToken cancellationToken = default);

public sealed class PreparedDocument : IDisposable
{
    public Document Document { get; }
    public Container Commit();
    public void Dispose();
}
```

準備済みの文書は非アクティブで、履歴と現在表示中の文書は維持される。ホストは `Document` に JavaScript ランタイム、API 操作、エンティティ変更権限を登録してから、メインスレッドで `Commit()` する。`OpenAsync` と `OpenMarkupAsync` は準備に続けて確定する従来の使い方を維持する。この 3 つの構築 API はナビゲーションハンドラーを呼び直さない。

```csharp
using var pending = await manager.PrepareMarkupAsync(
    markup, baseUri, request.SourceDocument, OpenMode.self, parameter, sourceLifetime);
ConfigureRuntimeAndPermissions(pending.Document);
sourceLifetime.ThrowIfCancellationRequested();
EnsureCurrentSession();
pending.Commit();
return LinkOutcome.Handled;
```

- 確定前の `Dispose()` は作成した文書を解放する。確定すると所有権が Container に移るため、その後の `Dispose()` で表示中の文書は生存する。破棄後や二度目の `Commit()` は `InvalidOperationException`。取消や競合で失効した準備の最初の `Commit()` では `OperationCanceledException` が発生することがある。再試行するときは新しく準備する。
- 発生元を渡す場合は、その Manager が所有する Container の現在の有効な文書を指定する。同じ Container の置換は準備の開始順を追跡する。別の置換が先に開始された場合や履歴を往復した場合、古い準備結果は確定できない。別 Container や独立した新規オープンには、共通の連番を設けない。
- 確定前の検査や仮登録後に失敗した場合は現在の文書と前後の履歴を維持する。成功した時点で所有権を移し、前方履歴の破棄と上限調整を行う。確定後に JavaScript が失敗した場合や Unity がライフサイクルコールバック内で捕捉した例外、表示後の遅延ロード失敗は巻き戻しの対象外。

## 通知と既存 API からの移行

```csharp
public IHomlNavigationHandler NavigationHandler { get; set; }
public LinkPolicy NavigationPolicy { get; set; }
public event Action<HomlLinkRequest, LinkOutcome> NavigationCompleted;
public event postInitDocument DocumentInitialized;
public event postRenewDocument DocumentRenewed;
public event postLinkAction LinkReady;
public event Action<Document, JavaScriptFaultKind, Exception> JavaScriptFaulted;

public interface IHomlNavigationHandler
{
    UniTask<LinkOutcome> NavigateAsync(HomlLinkRequest request, CancellationToken sourceLifetime);
}
```

初期化と置換は確定後に該当する通知が 1 回届く。`LinkReady` はリンクの生成時に届く通知。`JavaScriptFaulted` は `Start` または `Update` の実行障害を文書とともに通知する。通常の取消では発火しない。購読者の例外は個別に捕捉され、他の購読者や確定済みの結果には波及しない。

既存の `setPostInitDocumentDelegate`、`setPostRenewDocumentDelegate`、`setPostLinkAction`、`_postLinkAction` は対応イベントと同じ購読リストを使う。購読を解除する場合は同一のデリゲートを保持して対応イベントから `-=` する。`OnClickHandler` と `Link.linkAction()` は共通の選択処理を通る。遷移先の決定は `NavigationHandler`、生成済みリンクの観測は `LinkReady` に登録する。

## テスト実行

Unity ホストプロジェクトの `Packages/manifest.json` にローカルの HOMLCore とホスト依存パッケージを設定し、`testables` に `com.ohoooo.homlcore` を追加する。ホストには既存の MoonSharp、UniTask、UniVRM、TextMeshPro のアセンブリを用意する。Edit Mode スイートには実際に Play Mode に入るケースが含まれ、404 のテストはテスト内で起動するループバック HTTP サーバーを使う。

```text
Unity.exe -batchmode -nographics -projectPath <host-project> -runTests -testPlatform EditMode -testResults <results.xml> -logFile <editor.log>
```
