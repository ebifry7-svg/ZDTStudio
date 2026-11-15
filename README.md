# ZDT Studio

ZOOM の MTR（**LiveTrak L-12** / **R24**）が SD カードに作るプロジェクトファイル `PRJDATA.ZDT` を
Windows 上で直接読み書きし、トラックや WAV を実機での操作なしで管理するツールです。

**ダウンロードは配布元から: https://tools.x0.com/zdtstudio**

このリポジトリではソースコードを公開していますが、ビルド済みの実行ファイルは置いていません。

## ライセンス

使用条件は [EULA.txt](EULA.txt)（[English](EULA.en.txt)）に従います。
ビルドしたものの再配布はご遠慮ください。

## ビルド

Windows と .NET 9 SDK が必要です。

```
dotnet build src/L12.App/L12.App.csproj -c Release
```

実行ファイルは `src/L12.App/bin/Release/net9.0-windows/ZDTStudio.exe` にできます。
配布版と同じ単一 exe にするには:

```
dotnet publish src/L12.App/L12.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out
```

## 構成

```
src/L12.Core/       L-12 のファイル形式（PRJDATA.ZDT / WAV / プロジェクト）
src/R24.Core/       R24 のファイル形式
src/ZDT.AppCore/    画面に依存しない層（ViewModel など）
src/ZDT.Audio.Sdl/  SDL2 によるプレビュー再生
src/L12.App/        WPF アプリ本体（ZDTStudio.exe）
```

`src/*/Resources/` のテンプレートは、新規プロジェクトを作るための初期データで、MTR 本体が生成したファイルです。

ファイル形式はメーカーの公開仕様ではなく、実機が書き出したデータの解析から推定したものです。
理解できているフィールドだけを書き換え、それ以外のデータはそのまま残します。

## 参考にしたもの

- [sean-e/LivetrakPort](https://github.com/sean-e/LivetrakPort)（The Unlicense）: L-12 のフィールドオフセット
- [bananu7/livetrak-web](https://github.com/bananu7/livetrak-web): マーカーの仕様

コードの流用はありません。同梱しているライブラリの表示は [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) にあります。

---

ZOOM、LiveTrak、R24 は株式会社ズームの商標です。本ソフトウェアは同社とは関係のない非公式のツールです。
