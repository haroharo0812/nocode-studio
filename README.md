# ノーコード開発スタジオ(nocode-studio)

画面・DB設計・レポート・BI・通知を、ドラッグ&ドロップで作る業務アプリ開発ツールです。C# / .NET 10 Windows Forms + SQL Server で動きます。

機能の説明は [docs/manual/ノーコード開発スタジオ_機能説明書.pdf](docs/manual/ノーコード開発スタジオ_機能説明書.pdf)(A4 20 ページ)にあります。

## できること

| 機能 | 内容 |
|---|---|
| DB設計 | ER 図にテーブルを置き、項目の型(11 種)をドロップ。差分 SQL を確認してから SQL Server に反映(失敗時は全取り消し、改名はデータを保持) |
| データ | 表で直接編集、CSV 取り込み(参照は名前で可・UTF-8/Shift_JIS 自動判別)・書き出し |
| 画面 | 項目をドロップするとラベル+入力欄。明細一覧(子テーブル)・ボタン(9 種の動作) |
| レポート | 7 バンド、グループ小計・総合計・ページ番号。印刷・PDF・PNG・CSV |
| BI | KPI・縦棒・横棒・折れ線・円・集計表。項目をグラフへドロップして集計 |
| 通知 | 追加・更新・削除・毎日のチェックをきっかけに、通知センター・デスクトップ・メール・Teams/Slack へ |

## 構成

```
NoCodeStudio.slnx
src/NoCodeStudio.Core   定義の保存、DDL の差分計算、データ操作、レポート割付け、BI 集計、通知
src/NoCodeStudio.App    スタジオ(設計画面)と実行画面(WinForms)
tests/NoCodeStudio.Tests 自動テスト 59 件(xUnit。SQL Server を使う結合テストを含む)
docs/manual             機能説明書(PDF と元の HTML・画像)
```

## 動かし方

- 必要なもの: Windows 11、.NET 10 SDK、SQL Server 2022 Express(`.\SQLEXPRESS`)
- 起動: `dotnet run --project src/NoCodeStudio.App`
  - 初回起動で DB `NoCodeStudioDb` とサンプルアプリ「顧客・受注管理」を自動作成
  - 接続先は実行フォルダの `appsettings.json` で変更
- テスト: `dotnet test tests/NoCodeStudio.Tests`(`NoCodeStudioDb_Test` を毎回作り直す)
- 画面の自動確認: `NoCodeStudio.App.exe --shots <フォルダ>`(全画面を開いて PNG に保存)
- その他の起動引数: `--run <アプリID>`(作ったアプリだけを開く)、`--notify-check`(定期チェックを実行して終了)
