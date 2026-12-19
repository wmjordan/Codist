using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using CLR;
using Codist.SyntaxHighlight;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;

namespace Codist.Margins;

/// <summary>
/// Helper class to handle the rendering of the members and symbol references margin.
/// </summary>
sealed class CSharpMargin : MarginElementBase, IWpfTextViewMargin
{
	//todo user customizable opacity of markers
	const double Padding = 3, LineSize = 2, TypeLineSize = 1, TypeAlpha = 0.5, MemberAlpha = 0.5;

	IWpfTextView _View;
	CancellationTokenSource _Cancellation = new CancellationTokenSource();
	MemberMarker _MemberMarker;
	SymbolReferenceMarker _SymbolReferenceMarker;
	ITextBufferParser _Parser;
	double _MarkerSize, _FullMarkerSize;

	/// <summary>
	/// Constructor for the <see cref="CSharpMargin"/>.
	/// </summary>
	/// <param name="textView">ITextView to which this <see cref="CSharpMargin"/> will be attached.</param>
	/// <param name="verticalScrollbar">Vertical scrollbar of the ITextViewHost that contains <paramref name="textView"/>.</param>
	public CSharpMargin(IWpfTextView textView, IVerticalScrollBar verticalScrollbar)
		: base(textView) {
		_View = textView;
		_MemberMarker = new MemberMarker(verticalScrollbar, this);
		_Parser = CSharpParser.GetOrCreate(textView).GetParser(textView.TextBuffer);
		_SymbolReferenceMarker = new SymbolReferenceMarker(verticalScrollbar, this);

		Config.RegisterUpdateHandler(UpdateCSharpMembersMarginConfig);
		UpdateCSharpMembersMarginConfig(new ConfigUpdatedEventArgs(null, Features.ScrollbarMarkers));
	}

	void LoadConfig() {
		if (Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.SymbolReference)) {
			_SymbolReferenceMarker.HookEvents();
		}
		_MarkerSize = Config.Instance.ScrollbarMarker.MarkerSize;
		_FullMarkerSize = _MarkerSize + _MarkerSize;
		Width = _FullMarkerSize + Padding;
	}

	[SuppressMessage("Usage", Suppression.VSTHRD100, Justification = Suppression.EventHandler)]
	async void ParserStateUpdated(object sender, EventArgs<SemanticState> e) {
		try {
			var ct = SyncHelper.CancelAndRetainToken(ref _Cancellation);
			await Task.Delay(400).ConfigureAwait(false);
			// the view could be closed here, thus we need to take caution, otherwise VS will crash
			if (_View?.IsClosed != false) {
				return;
			}
			if (Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.MemberDeclaration)) {
				var m = _MemberMarker;
				if (m != null) {
					await m.UpdateAsync(e.Data, ct).ConfigureAwait(false);
				}
			}
			if (Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.SymbolReference)) {
				var m = _SymbolReferenceMarker;
				if (m != null) {
					await m.UpdateAsync(e.Data, ct).ConfigureAwait(false);
				}
			}
			await SyncHelper.SwitchToMainThreadAsync(ct);
			InvalidateVisual();
		}
		catch (OperationCanceledException) {
			//ignore the exception.
		}
	}

	bool ITextViewMargin.Enabled => IsVisible;
	FrameworkElement IWpfTextViewMargin.VisualElement => this;
	public override string MarginName => nameof(CSharpMargin);
	public override double MarginSize => Width;

	/// <summary>
	/// Override for the FrameworkElement's OnRender. When called, redraw all markers.
	/// </summary>
	protected override void OnRender(DrawingContext drawingContext) {
		base.OnRender(drawingContext);
		if (Config.Instance.MarkerOptions.HasAnyFlag(MarkerOptions.MemberDeclaration | MarkerOptions.RegionDirective)) {
			try {
				_MemberMarker.Render(drawingContext);
			}
			catch (Exception ex) {
				Controls.MessageWindow.Error(ex);
				return;
			}
		}
		if (Config.Instance.MarkerOptions.HasAnyFlag(MarkerOptions.SymbolReference)) {
			try {
				_SymbolReferenceMarker.Render(drawingContext);
			}
			catch (Exception ex) {
				Controls.MessageWindow.Error(ex);
				return;
			}
		}
	}

	void UpdateCSharpMembersMarginConfig(ConfigUpdatedEventArgs e) {
		if (!e.UpdatedFeature.MatchFlags(Features.ScrollbarMarkers)) {
			return;
		}
		LoadConfig();
		_Parser.StateUpdated -= ParserStateUpdated;
		if (Config.Instance.Features.MatchFlags(Features.ScrollbarMarkers)) {
			_Parser.StateUpdated += ParserStateUpdated;
			if (_Parser.TryGetSemanticState(_View.TextSnapshot, out var state)) {
				ParserStateUpdated(_Parser, new EventArgs<SemanticState>(state));
			}
			SymbolReferenceMarker.Refresh();
		}
		else {
			if (Visibility == Visibility.Visible) {
				Visibility = Visibility.Collapsed;
				InvalidateVisual();
			}
			return;
		}
		var setVisible = IsFeatureEnabled && Config.Instance.MarkerOptions.HasAnyFlag(MarkerOptions.MemberMarginMask);
		var visible = Visibility == Visibility.Visible;
		if (!setVisible && visible) {
			Visibility = Visibility.Collapsed;
			_SymbolReferenceMarker.UnhookEvents();
		}
		else if (setVisible && !visible) {
			Visibility = Visibility.Visible;
			if (Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.SymbolReference)) {
				_SymbolReferenceMarker.HookEvents();
			}
		}
		if (Visibility == Visibility.Visible) {
			InvalidateVisual();
		}
	}

	public override void Dispose() {
		if (_View != null) {
			Config.UnregisterUpdateHandler(UpdateCSharpMembersMarginConfig);
			_MemberMarker.Dispose();
			_SymbolReferenceMarker.Dispose();
			_Cancellation.CancelAndDispose();
			_Parser.Dispose();
			_Parser = null;
			_MemberMarker = null;
			_SymbolReferenceMarker = null;
			_View = null;
		}
	}

	sealed class MemberMarker
	{
		// a lazy cache for related brushes, which should has its fields initialized or updated only in the Main thread
		static PenStore __PenStore;

		IVerticalScrollBar _ScrollBar;
		CSharpMargin _Margin;
		CodeBlock _CodeBlock;
		List<DirectiveTriviaSyntax> _Regions;

		static MemberMarker() {
			FormatStore.ClassificationFormatMapChanged += FormatStore_ClassificationFormatMapChanged;
		}

		public MemberMarker(IVerticalScrollBar verticalScrollbar, CSharpMargin margin) {
			_ScrollBar = verticalScrollbar;
			_Margin = margin;
			__PenStore ??= new();
		}

		static void FormatStore_ClassificationFormatMapChanged(object sender, EventArgs<IEnumerable<IClassificationType>> e) {
			if (sender is IFormatCache c && c.Category == Constants.CodeText) {
				__PenStore = null;
			}
		}

		public async Task UpdateAsync(SemanticState state, CancellationToken ct) {
			var rootDoc = await state.Model.SyntaxTree.GetRootAsync(ct).ConfigureAwait(false);
			var snapshot = state.Snapshot;
			var root = new CodeBlock(null, CodeMemberType.Root, null, snapshot.ToSnapshotSpan(), 0);
			ParseSyntaxNode(snapshot, rootDoc, root, 0, ct);
			_CodeBlock = root;
			_Regions = Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.RegionDirective)
				? state.Model.SyntaxTree.GetCompilationUnitRoot(ct).GetDirectives(d => d.IsKind(SyntaxKind.RegionDirectiveTrivia))
				: null;
		}

		static void ParseSyntaxNode(ITextSnapshot snapshot, SyntaxNode parentSyntaxNode, CodeBlock parentCodeBlockNode, int level, CancellationToken token) {
			if (token.IsCancellationRequested
				|| parentSyntaxNode.SyntaxTree.Length > snapshot.Length) {
				throw new TaskCanceledException();
			}

			foreach (var node in parentSyntaxNode.ChildNodes()) {
				var type = MatchDeclaration(node);
				if (type == CodeMemberType.Unknown) {
					ParseSyntaxNode(snapshot, node, parentCodeBlockNode, level, token);
					continue;
				}

				var name = (node as BaseTypeDeclarationSyntax)?.Identifier ?? (node as MethodDeclarationSyntax)?.Identifier;
				var child = new CodeBlock(parentCodeBlockNode, type, name?.Text, new SnapshotSpan(snapshot, node.SpanStart, node.Span.Length), level + 1);
				if (type > CodeMemberType.Type) {
					continue;
				}
				ParseSyntaxNode(snapshot, node, child, level + 1, token);
			}
		}

		static CodeMemberType MatchDeclaration(SyntaxNode node) {
			return node.Kind() switch {
				SyntaxKind.ClassDeclaration
					or (SyntaxKind)SyntaxKindEx.RecordDeclaration => CodeMemberType.Class,
				SyntaxKind.InterfaceDeclaration => CodeMemberType.Interface,
				SyntaxKind.StructDeclaration => CodeMemberType.Struct,
				SyntaxKind.EnumDeclaration => CodeMemberType.Enum,
				SyntaxKind.ConstructorDeclaration
					or SyntaxKind.DestructorDeclaration => CodeMemberType.Constructor,
				SyntaxKind.MethodDeclaration
					or SyntaxKind.OperatorDeclaration
					or SyntaxKind.ConversionOperatorDeclaration => CodeMemberType.Method,
				SyntaxKind.IndexerDeclaration
					or SyntaxKind.PropertyDeclaration => CodeMemberType.Property,
				SyntaxKind.FieldDeclaration => CodeMemberType.Field,
				SyntaxKind.EventDeclaration
					or SyntaxKind.EventFieldDeclaration => CodeMemberType.Event,
				SyntaxKind.DelegateDeclaration => CodeMemberType.Delegate,
				_ => CodeMemberType.Unknown,
			};
		}

		internal void Dispose() {
			if (_Margin != null) {
				_ScrollBar = null;
				_Margin = null;
			}
		}

		internal void Render(DrawingContext drawingContext) {
			const int showMemberDeclarationThreshold = 30, longDeclarationLines = 50, labelSize = 8;
			var snapshot = _Margin._View.TextSnapshot;
			var regions = _Regions;
			var penStore = __PenStore ??= new();
			if (regions != null && Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.RegionDirective)) {
				DrawRegions(drawingContext, penStore, labelSize, snapshot, regions);
			}

			var codeBlock = _CodeBlock;
			if (codeBlock != null && Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.MemberDeclaration)) {
				DrawCodeBlockLines(drawingContext, penStore, showMemberDeclarationThreshold, longDeclarationLines, labelSize, snapshot, codeBlock.GetDescendants());
			}
		}

		void DrawCodeBlockLines(DrawingContext drawingContext, PenStore penStore, int showMemberDeclarationThreshold, int longDeclarationLines, int labelSize, ITextSnapshot snapshot, IEnumerable<CodeBlock> codeBlocks) {
			var snapshotLength = snapshot.Length;
			var memberLevel = 0;
			var memberType = CodeMemberType.Root;
			SnapshotPoint rangeFrom = default, rangeTo = default;
			var dt = ImmutableArray.CreateBuilder<DrawText>();
			double y1, y2;
			FormattedText text;
			var markerSize = _Margin._MarkerSize;
			var fullMarker = _Margin._FullMarkerSize;

			foreach (var block in codeBlocks) {
				if (_Margin._Cancellation?.IsCancellationRequested != false) {
					break;
				}
				var type = block.Type;
				if (type == CodeMemberType.Root) {
					continue;
				}
				// check line counts of the member and draw marker line if longer than predefined length
				var span = block.Span;
				if (span.End >= snapshotLength) {
					continue;
				}
				var end = new SnapshotPoint(snapshot, span.End);
				var start = new SnapshotPoint(snapshot, span.Start);
				var level = block.Level;
				Pen pen;
				if (Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.LongMemberDeclaration) && span.Length > 150 && IsMember(type)) {
					var lineCount = snapshot.GetLineNumberFromPosition(end) - snapshot.GetLineNumberFromPosition(start);
					y1 = _ScrollBar.GetYCoordinateOfBufferPosition(start);
					y2 = _ScrollBar.GetYCoordinateOfBufferPosition(end);
					pen = null;
					if (lineCount >= longDeclarationLines) {
						pen = penStore.GetPenForCodeMemberType(type);
						drawingContext.DrawLine(pen, new Point(level, y1), new Point(_Margin.ActualWidth, y1));
						drawingContext.DrawLine(pen, new Point(level, y1), new Point(level, y2));
						drawingContext.DrawLine(pen, new Point(level, y2), new Point(_Margin.ActualWidth, y2));
					}
					y2 -= y1;
					if (y2 > showMemberDeclarationThreshold && block.Name != null) {
						pen ??= penStore.GetPenForCodeMemberType(type);
						if (pen.Brush != null) {
							text = WpfHelper.ToFormattedText(block.Name, labelSize, pen.Brush.Alpha(y2 / _Margin.ActualHeight * 0.5 + 0.5));
							dt.Add(new DrawText(text, y2, new Point(level + markerSize, y1 -= text.Height / 2)));
						}
					}
				}

				if (IsType(type)) {
					if (IsMember(memberType)) {
						// draw range for previous grouped members
						y1 = _ScrollBar.GetYCoordinateOfBufferPosition(rangeFrom);
						y2 = _ScrollBar.GetYCoordinateOfBufferPosition(rangeTo);
						drawingContext.DrawLine(penStore.GetPenForCodeMemberType(memberType), new Point(memberLevel, y1), new Point(memberLevel, y2));
					}
					// draw type declaration line
					pen = penStore.GetPenForCodeMemberType(type);
					y1 = _ScrollBar.GetYCoordinateOfBufferPosition(start);
					y2 = _ScrollBar.GetYCoordinateOfBufferPosition(end);
					drawingContext.DrawRectangle(pen.Brush.Alpha(1), pen, new Rect(level - markerSize, y1 - markerSize, fullMarker, fullMarker));
					drawingContext.DrawLine(pen, new Point(level, y1), new Point(level, y2));
					if (Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.TypeDeclaration) && block.Name != null) {
						// draw type name
						text = WpfHelper.ToFormattedText(block.Name, labelSize, pen.Brush.Alpha(1))
							.SetBold();
						if (level != 1) {
							text.SetFontStyle(FontStyles.Italic);
						}
						y2 -= y1;
						dt.Add(new DrawText(text, y2, new Point(level + markerSize, y1 -= text.Height / 2)));
					}
					// mark the beginning of the range
					memberType = type;
					rangeFrom = start;
					continue;
				}
				if (Config.Instance.MarkerOptions.MatchFlags(MarkerOptions.MethodDeclaration)) {
					if (type == CodeMemberType.Method) {
						if (penStore.Method.Brush != null) {
							drawingContext.DrawRectangle(penStore.Method.Brush.Alpha(1), penStore.Method, new Rect(level - markerSize, _ScrollBar.GetYCoordinateOfBufferPosition(start) - markerSize, fullMarker, fullMarker));
						}
					}
					else if (type == CodeMemberType.Constructor) {
						if (penStore.Constructor.Brush != null) {
							drawingContext.DrawRectangle(penStore.Constructor.Brush.Alpha(1), penStore.Constructor, new Rect(level - markerSize, _ScrollBar.GetYCoordinateOfBufferPosition(start) - markerSize, fullMarker, fullMarker));
						}
					}
				}
				if (type == memberType) {
					// expand the range to the end of the tag
					rangeTo = end;
				}
				else {
					if (IsMember(memberType)) {
						// draw range for previous grouped members
						y1 = _ScrollBar.GetYCoordinateOfBufferPosition(rangeFrom);
						y2 = _ScrollBar.GetYCoordinateOfBufferPosition(rangeTo);
						drawingContext.DrawLine(penStore.GetPenForCodeMemberType(memberType), new Point(level, y1), new Point(level, y2));
					}
					memberType = type;
					rangeFrom = start;
					rangeTo = end;
					memberLevel = level;
				}
			}
			if (IsMember(memberType)) {
				// draw range for previous grouped members
				y1 = _ScrollBar.GetYCoordinateOfBufferPosition(rangeFrom);
				y2 = _ScrollBar.GetYCoordinateOfBufferPosition(rangeTo);
				drawingContext.DrawLine(penStore.GetPenForCodeMemberType(memberType), new Point(memberLevel, y1), new Point(memberLevel, y2));
			}
			// adjust and write text on scrollbar margins
			var tc = dt.Count;
			switch (tc) {
				case 0: return;
				case 1:
					drawingContext.DrawText(dt[0].Text, dt[0].Point);
					return;
			}
			DrawText t, tPrev = null;
			for (int i = tc - 1; i >= 0; i--) {
				t = dt[i];
				// not overlapped, otherwise use the larger one
				if (tPrev == null) {
					tPrev = t;
					t = dt[i - 1];
					if (t.Point.Y + t.Text.Height * 0.7 < tPrev.Point.Y || tPrev.YSpan < t.YSpan) {
						drawingContext.DrawText(tPrev.Text, tPrev.Point);
					}
				}
				else if (t.Point.Y + t.Text.Height * 0.7 < tPrev.Point.Y || tPrev.YSpan < t.YSpan) {
					drawingContext.DrawText(t.Text, t.Point);
					tPrev = t;
				}
				else if (i == 0) {
					drawingContext.DrawText(t.Text, new Point(t.Point.X, t.Point.Y - t.Text.Height * 0.3));
				}
			}
		}

		void DrawRegions(DrawingContext drawingContext, PenStore penStore, int labelSize, ITextSnapshot snapshot, List<DirectiveTriviaSyntax> regions) {
			foreach (var region in regions.OfType<RegionDirectiveTriviaSyntax>()) {
				var s = region.GetDeclarationSignature();
				if (s != null) {
					var text = WpfHelper.ToFormattedText(s, labelSize, penStore.RegionForeground);
					SnapshotPoint rp;
					try {
						rp = new SnapshotPoint(snapshot, region.SpanStart);
					}
					catch (ArgumentOutOfRangeException) {
						break;
					}
					var p = new Point(5, _ScrollBar.GetYCoordinateOfBufferPosition(rp) - text.Height / 2);
					if (penStore.RegionBackground != null) {
						drawingContext.DrawRectangle(penStore.RegionBackground, null, new Rect(p, new Size(text.Width, text.Height)));
					}
					drawingContext.DrawText(text, p);
				}
			}
		}

		static bool IsType(CodeMemberType type) {
			return type.IsInside(CodeMemberType.Root, CodeMemberType.Member);
		}

		static bool IsMember(CodeMemberType type) {
			return type.IsInside(CodeMemberType.Member, CodeMemberType.Other);
		}

		[DebuggerDisplay("{GetDebuggerString()}")]
		sealed class CodeBlock
		{
			public CodeBlock(CodeBlock parent, CodeMemberType type, string name, SnapshotSpan span, int level) {
				Parent = parent;
				parent?.Children.Add(this);
				Type = type;
				Name = name;
				Span = span;
				Level = level;
			}

			public CodeBlock Parent { get; }
			public IList<CodeBlock> Children { get; } = [];
			public SnapshotSpan Span { get; }
			public CodeMemberType Type { get; }
			public int Level { get; }

			public string Name { get; }

			public IEnumerable<CodeBlock> GetDescendants() {
				foreach (var child in Children) {
					yield return child;
					foreach (var grandChild in child.GetDescendants()) {
						yield return grandChild;
					}
				}
			}

			string GetDebuggerString() {
				return $"{new string('.', Level)}{Type}: {Span.GetText()}";
			}
		}

		enum CodeMemberType
		{
			Root, Class, Interface, Struct, Type = Struct, Enum, Delegate, Member, Constructor, Property, Method, Field, Event, Other, Unknown
		}

		sealed class PenStore
		{
			internal readonly Pen Class, Interface, Struct, Enum, Event, Delegate, Constructor, Method, Property, Field, Region;
			internal readonly Brush RegionForeground, RegionBackground;

			public PenStore() {
				var formatMap = FormatStore.DefaultClassificationFormatMap;
				var f = SymbolFormatter.Instance;
				Class = new Pen(f.Class.Alpha(TypeAlpha).MakeFrozen(), TypeLineSize).MakeFrozen();
				Interface = new Pen(f.Interface.Alpha(TypeAlpha).MakeFrozen(), TypeLineSize).MakeFrozen();
				Struct = new Pen(f.Struct.Alpha(TypeAlpha).MakeFrozen(), TypeLineSize).MakeFrozen();
				Constructor = new Pen(formatMap.GetRunProperties(Constants.CSharpConstructorMethodName).ForegroundBrush.Alpha(MemberAlpha).MakeFrozen(), LineSize).MakeFrozen();
				Delegate = new Pen(f.Delegate.Alpha(MemberAlpha).MakeFrozen(), LineSize).MakeFrozen();
				Enum = new Pen(f.Enum.Alpha(TypeAlpha).MakeFrozen(), TypeLineSize).MakeFrozen();
				Event = new Pen(f.Event.Alpha(MemberAlpha).MakeFrozen(), LineSize).MakeFrozen();
				Field = new Pen(f.Field.Alpha(MemberAlpha).MakeFrozen(), LineSize).MakeFrozen();
				Method = new Pen(f.Method.Alpha(MemberAlpha).MakeFrozen(), LineSize).MakeFrozen();
				Property = new Pen(f.Property.Alpha(MemberAlpha).MakeFrozen(), LineSize).MakeFrozen();
				var p = formatMap.GetRunProperties(Constants.CodePreprocessorText);
				RegionForeground = p.ForegroundBrush.Clone().MakeFrozen();
				RegionBackground = p.BackgroundBrush.Alpha(TypeAlpha).MakeFrozen();
				Region = new Pen(RegionBackground ?? RegionForeground, TypeLineSize).MakeFrozen();
			}

			internal Pen GetPenForCodeMemberType(CodeMemberType memberType) {
				return memberType switch {
					CodeMemberType.Class => Class,
					CodeMemberType.Interface => Interface,
					CodeMemberType.Struct => Struct,
					CodeMemberType.Enum => Enum,
					CodeMemberType.Event => Event,
					CodeMemberType.Delegate => Delegate,
					CodeMemberType.Constructor => Constructor,
					CodeMemberType.Property => Property,
					CodeMemberType.Method => Method,
					CodeMemberType.Field => Field,
					_ => null,
				};
			}
		}

		sealed class DrawText(FormattedText text, double ySpan, Point point)
		{
			public readonly FormattedText Text = text;
			public readonly Point Point = point;
			public readonly double YSpan = ySpan;

			public override string ToString() {
				return $"{Text.Text}@{Point.X},{Point.Y:0.00} H:{YSpan:0.00}";
			}
		}
	}

	sealed class SymbolReferenceMarker(IVerticalScrollBar verticalScrollbar, CSharpMargin margin)
	{
		const double MarkerMargin = 1;
		static PenStore __PenStore;
		IVerticalScrollBar _ScrollBar = verticalScrollbar;
		CSharpMargin _Margin = margin;
		List<ReferenceItem> _References;
		ISymbol _ActiveSymbol;
		CancellationTokenSource _Cancellation;

		internal static void Refresh() {
			__PenStore = null;
		}

		internal void HookEvents() {
			var view = _Margin._View;
			view.Selection.SelectionChanged -= UpdateReferences;
			view.Selection.SelectionChanged += UpdateReferences;
		}
		internal void UnhookEvents() {
			_Margin._View.Selection.SelectionChanged -= UpdateReferences;
		}
		internal void Dispose() {
			if (_Margin != null) {
				UnhookEvents();
				_Cancellation.CancelAndDispose();
				_ScrollBar = null;
				_Margin = null;
				_References = null;
				_ActiveSymbol = null;
			}
		}

		internal void Render(DrawingContext drawingContext) {
			var refs = _References;
			if (refs == null) {
				return;
			}
			var snapshot = _Margin._View.TextSnapshot;
			var snapshotLength = snapshot.Length;
			var penStore = __PenStore ??= new PenStore();
			var markerSize = _Margin._MarkerSize;
			var fullMarker = _Margin._FullMarkerSize;

			foreach (var item in refs) {
				if (_Margin._Cancellation?.IsCancellationRequested != false) {
					break;
				}
				if (item.Position >= snapshotLength) {
					continue;
				}
				SolidColorBrush b;
				Pen p = null;
				switch (item.Usage) {
					case SymbolUsageKind.Write:
						b = penStore.WriteMarker;
						break;
					case SymbolUsageKind.Write | SymbolUsageKind.SetNull:
						b = null;
						p = penStore.SetNullPen;
						break;
					case SymbolUsageKind.Usage:
						b = penStore.ReferenceMarker;
						p = penStore.DefinitionPen;
						break;
					default:
						b = penStore.ReferenceMarker;
						break;
				}
				var y = _ScrollBar.GetYCoordinateOfBufferPosition(new SnapshotPoint(snapshot, item.Position));
				drawingContext.DrawRectangle(b,
					p,
					item.Usage == SymbolUsageKind.Usage
						? new Rect(0, y - markerSize, fullMarker + MarkerMargin, fullMarker + MarkerMargin)
						: new Rect(MarkerMargin, y - markerSize, fullMarker, fullMarker));
			}
		}

		[SuppressMessage("Usage", Suppression.VSTHRD100, Justification = Suppression.EventHandler)]
		async void UpdateReferences(object sender, EventArgs e) {
			var ct = SyncHelper.CancelAndRetainToken(ref _Cancellation);
			try {
				if (await Task.Run(() => UpdateAsync(null, ct))) {
					await SyncHelper.SwitchToMainThreadAsync(ct);
					_Margin?.InvalidateVisual();
				}
			}
			catch (ObjectDisposedException) {
				// ignore exception
			}
			catch (OperationCanceledException) {
				// ignore canceled
			}
			catch (Exception ex) {
				try {
					await SyncHelper.SwitchToMainThreadAsync(ct);
					Controls.MessageWindow.Error(ex, null, null, this);
				}
				catch (OperationCanceledException) {
				}
			}
		}

		public async Task<bool> UpdateAsync(SemanticState state, CancellationToken cancellationToken) {
			var margin = _Margin;
			ISymbol symbol = null;
			if (state != null || margin._Parser.TryGetSemanticState(margin._View.TextSnapshot, out state)) {
				symbol = await state.GetSymbolAsync(margin._View.GetCaretPosition(), cancellationToken).ConfigureAwait(false);
			}
			if (ReferenceEquals(Interlocked.Exchange(ref _ActiveSymbol, symbol), symbol)) {
				return false;
			}
			if (symbol == null) {
				if (_References == null) {
					return false;
				}
				_References = null;
				return true;
			}
			List<ReferenceItem> r = null;
			var docSet = ImmutableSortedSet.Create(state.Document);
			symbol = symbol.GetAliasTarget();
			var refs = await SymbolFinder.FindReferencesAsync(symbol, state.Document.Project.Solution, docSet, cancellationToken).ConfigureAwait(false);
			if (symbol.Kind == SymbolKind.Parameter
				&& (symbol = ((IParameterSymbol)symbol).GetAutoPropertyForRecordParameter()) != null) {
				refs = refs.Concat(await SymbolFinder.FindReferencesAsync(symbol, state.Document.Project.Solution, docSet, cancellationToken).ConfigureAwait(false));
			}
			AddReferenceItems(ref r, refs, state.Model.SyntaxTree, state.GetCompilationUnit(cancellationToken), cancellationToken);
			_References = r;
			return true;
		}

		static void AddReferenceItems(ref List<ReferenceItem> r, IEnumerable<ReferencedSymbol> referencePoints, SyntaxTree syntaxTree, CompilationUnitSyntax compilationUnit, CancellationToken cancellationToken) {
			foreach (var item in referencePoints) {
				if (cancellationToken.IsCancellationRequested) {
					break;
				}

				#region Add reference points
				var pu = CodeAnalysisHelper.GetPotentialUsageKinds(item.Definition);
				foreach (var loc in item.Locations) {
					var span = loc.Location.SourceSpan;
					AddItem(ref r, span.Start, CodeAnalysisHelper.GetUsageKind(pu, compilationUnit.FindNode(span)));
				}
				#endregion

				if (item.Definition.ContainingAssembly.GetSourceType() == AssemblySource.Metadata) {
					continue;
				}

				#region Add declaration marker
				foreach (var loc in item.Definition.DeclaringSyntaxReferences) {
					if (loc.SyntaxTree == syntaxTree) {
						AddItem(ref r, loc.Span.Start, SymbolUsageKind.Usage);
					}
				}
				#endregion
			}
		}

		static void AddItem(ref List<ReferenceItem> r, int position, SymbolUsageKind usage) {
			r ??= [];
			r.Add(new ReferenceItem(position, usage));
		}

		sealed class PenStore
		{
			public readonly SolidColorBrush WriteMarker, ReferenceMarker;
			public readonly Pen SetNullPen, DefinitionPen;

			public PenStore() {
				var config = Config.Instance.SymbolReferenceMarkerSettings;
				WriteMarker = new SolidColorBrush(config.WriteMarker).MakeFrozen();
				ReferenceMarker = new SolidColorBrush(config.ReferenceMarker).MakeFrozen();
				SetNullPen = new Pen(WriteMarker, 1).MakeFrozen();
				DefinitionPen = new Pen(new SolidColorBrush(config.SymbolDefinition).MakeFrozen(), 1).MakeFrozen();
			}
		}

		readonly struct ReferenceItem(int position, SymbolUsageKind usage)
		{
			public readonly int Position = position;
			public readonly SymbolUsageKind Usage = usage;
		}
	}
}
