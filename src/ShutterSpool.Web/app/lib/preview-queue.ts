import { createReadPool } from './read-pool';

export const withPreviewSlot = createReadPool(4).run;
