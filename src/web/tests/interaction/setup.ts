import { configure } from '@testing-library/react';

// The first render of a file loads the app's lazy routes; on a loaded build agent that can exceed the 1s default.
configure({ asyncUtilTimeout: 10000 });
