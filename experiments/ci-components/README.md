# 借用 ClassIsland 组件：实验记录（分支 experiment/1.4.10-borrow-ci-components）

> 状态：**实验分支，不合并进 main。** 回退方式：`git checkout main`，分支可随时删除。
> 目标（1.4.10 清单第 14 条）：尝试直接引用 ClassIsland 程序集 / 插件 API 借用它的组件，
> 而不是全部自实现；要求保证版本兼容，失败可回退。

## 结论（先写结果）

**编译期「借用 CI 的组件」不可行；运行期反射借用可行但违背稳定性目标，因此本分支不做代码改动，
只保留这份结论与后续可执行的步骤。**

## 证据

1. `ClassIsland.PluginSdk 2.1.0.1` 这个包**只有一个 4 KB 的壳程序集**
   （`lib/net8.0/ClassIsland.PluginSdk.dll`），它的作用是依赖 `ClassIsland.Core` + `ClassIsland.Shared`，
   本身不含任何组件实现。
2. `ClassIsland.Core 2.1.0.1` 里能借的是**基础设施**：`IComponentsService`（`CurrentComponents` /
   `GetComponent` / `ComponentConfigs` / `RefreshConfigs`）、`ComponentPresenter`、
   `Models.Components.ComponentSettings`、`FluentIcon` 等；查 `ClassIsland.Core.xml` 的
   `T:ClassIsland.Core.Controls.*` 与 `T:ClassIsland.Core.Models.Components.*` 没有天气/日期/倒计时组件的类型。
3. 天气、日期、倒计时、文本提醒这些**组件实现位于宿主主程序 `ClassIsland.dll`**，而插件的编译引用里没有它
   （SDK 包不含主程序程序集），所以「直接引用 ClassIsland 程序集」在编译期拿不到那些类型。

## 如果将来一定要试，可行的最小实验（未执行）

1. 在 `LargeScreenClockRevived.csproj` 加一个默认关闭的编译符号：
   `<DefineConstants Condition="'$(BorrowCiComponents)'=='true'">$(DefineConstants);BORROW_CI_COMPONENTS</DefineConstants>`
2. 新增 `Views/CiComponentStrip.cs`（`#if BORROW_CI_COMPONENTS`）：
   `IComponentsService.CurrentComponents` → 每个 `ComponentSettings` 丢给 `ComponentPresenter`，
   放进一个 `StackPanel`，替换我们自己的天气/日期/倒计时 Host。
3. 用 `dotnet build -p:BorrowCiComponents=true` 验证能编过，再在真机比对：与 CI 主界面的一致性、
   全屏下的字号/间距是否被 CI 的主题约束（**这点大概率不可接受**：与 1.4.10「组件可独立变形」直接冲突）。
4. 失败即删分支；成功也要评估「CI 升级会不会碎」——我们只声明 `apiVersion 2.1.0.0`。

## 为什么主线不做

- **省不了包体**：包体大头是 WebView2 的两套东西（约 1.4 MB 未压缩），与组件实现无关。
  借 `IComponentsService` 只能少几百行自己的 C#，压缩后不足 20 KB。
- **会牺牲 1.4.10 刚做出来的能力**：CI 组件的字号/间距/主题由它自己控制，我们没法按组件单独调大小、变形、材质。
- 真要做包体优化，优先级应该是「WebView2 改成按需安装」而不是借组件（见 main 的 `.analysis/06-包体优化实验.md`）。
