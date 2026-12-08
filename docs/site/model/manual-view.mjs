import { createElement, useMemo } from 'react'
import { BBox } from 'likec4/core/geometry'
import { defineCustomComponents, useLikeC4ViewModel, xyflow } from 'likec4/react'

export default defineCustomComponents(({ wrap }) => ({
  LikeC4Diagram: wrap(({ Original, children, view, ...props }) => {
    const fittedView = useMemo(() => {
      const layout = view.sequenceLayout
      if (!layout) return view
      // LikeC4 1.61.1 can place branch frames and storage actors outside its sequence bounds.
      const bounds = BBox.merge(layout.bounds, ...layout.actors, ...layout.subflows, ...layout.parallelAreas, ...layout.compounds)
      return { ...view, sequenceLayout: { ...layout, bounds } }
    }, [view])
    const fitViewPadding = view.sequenceLayout && props.onCanvasClick
      ? { x: 16, top: 16, bottom: 72 }
      : props.fitViewPadding
    return createElement(Original, { ...props, view: fittedView, fitViewPadding }, children,
      props.onCanvasClick && createElement(xyflow.Panel, { position: 'bottom-right' },
        createElement(xyflow.ControlButton, {
          onClick: props.onCanvasClick,
          style: {
            width: 'auto', height: '2.5rem', paddingInline: '0.875rem',
            font: 'inherit', textDecoration: 'underline',
          },
        }, 'Explore diagram')),
    )
  }),
  LikeC4View: wrap(({ Original, ...props }) => {
    const sequence = useLikeC4ViewModel(props.viewId).isDynamicView()
    return createElement(Original, {
      ...props,
      injectFontCss: false,
      keepAspectRatio: sequence,
      style: sequence ? undefined : { height: 'clamp(22rem, 55vh, 38rem)' },
      mantineTheme: { fontFamily: 'Manrope, sans-serif' },
    })
  }),
}))
