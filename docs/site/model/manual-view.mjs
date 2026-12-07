import { createElement } from 'react'
import { defineCustomComponents, useLikeC4ViewModel, xyflow } from 'likec4/react'

export default defineCustomComponents(({ wrap }) => ({
  LikeC4Diagram: wrap(({ Original, children, ...props }) => createElement(Original, props, children,
    props.onCanvasClick && createElement(xyflow.Panel, { position: 'bottom-right' },
      createElement(xyflow.ControlButton, {
        onClick: props.onCanvasClick,
        style: {
          width: 'auto', height: '2.5rem', paddingInline: '0.875rem',
          font: 'inherit', textDecoration: 'underline',
        },
      }, 'Explore diagram')),
  )),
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
