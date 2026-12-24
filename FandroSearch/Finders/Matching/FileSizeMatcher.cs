using FandroSearch.Finders.Finding;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FandroSearch.Finders.Matching {

    public enum SizeState {
        B,
        KB,
        MB,
        GB,
        TB
    }

    public class FileSizeMatcher  : LongMatcher {
        private SizeState units = SizeState.B;

        /// <summary>
        /// 
        /// </summary>
        public SizeState Units { 
            get {
                return this.units;
            }
            set {
                this.units = value;
            }
        }

        /// <summary>
        /// The number of bytes in one of the chosen unit.
        /// </summary>
        private long getUnitSize() {
            switch (this.units) {
                case SizeState.KB:
                    return 1024L;
                case SizeState.MB:
                    return 1024L * 1024;
                case SizeState.GB:
                    return 1024L * 1024 * 1024;
                case SizeState.TB:
                    return 1024L * 1024 * 1024 * 1024;
                default:
                    return 1L;
            }
        }

        /// <summary>
        /// The compare value in bytes. A size that doesn't fit in a long is larger than any file.
        /// </summary>
        /// <returns></returns>
        protected virtual long convertCompareValueToUnit() {
            long unitSize = this.getUnitSize();

            return this.CompareValue > long.MaxValue / unitSize ? long.MaxValue : this.CompareValue * unitSize;
        }

        /// <summary>
        /// The file size in the chosen unit, rounded to the nearest whole number. Nobody who asks for
        /// files of 300 KB means exactly 307,200 bytes.
        /// </summary>
        private long getRoundedCurrentValue() {
            long unitSize = this.getUnitSize();
            long whole = this.CurrentValue / unitSize;

            return this.CurrentValue % unitSize >= unitSize - unitSize / 2 ? whole + 1 : whole;
        }

        /// <summary>
        /// "Equals" and "not equals" look at the rounded size, "less" and "greater" at the exact one.
        /// </summary>
        /// <returns></returns>
        public override bool DoMatch() {
            bool ret = false;
            switch (this.MatcherAction) {
                case MatcherEnums.MatcherAction.Equals:
                    ret = this.getRoundedCurrentValue() == this.CompareValue;
                    break;
                case MatcherEnums.MatcherAction.NotEquals:
                    ret = this.getRoundedCurrentValue() != this.CompareValue;
                    break;
                case MatcherEnums.MatcherAction.Less:
                    ret = this.CurrentValue < this.convertCompareValueToUnit();
                    break;
                case MatcherEnums.MatcherAction.Greater:
                    ret = this.CurrentValue > this.convertCompareValueToUnit();
                    break;
            }

            return ret;
        }

    }
}
