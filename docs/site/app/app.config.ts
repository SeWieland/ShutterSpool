export default defineAppConfig({
  header: {
    title: 'ShutterSpool',
    logo: { favicon: '/shutter.svg' },
  },
  github: false,
  ui: {
    colors: { primary: 'blue', neutral: 'zinc' },
    prose: { img: { defaultVariants: { zoom: false } } },
  },
})
